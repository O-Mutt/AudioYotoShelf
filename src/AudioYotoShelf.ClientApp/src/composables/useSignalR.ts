import { ref, shallowRef } from 'vue'
import {
  HubConnectionBuilder,
  HubConnectionState,
  HubConnection,
  LogLevel,
} from '@microsoft/signalr'
import type { CardSetProgressUpdate, TrackLiveState, TransferProgressUpdate } from '@/types'

// Shared singletons across every component that uses the hub, so the single
// 'TransferProgress' handler updates one map that all views render from.
// Shallow, so the handlers below can tell their own connection from a replaced one by identity
// (a deep ref would hand back a reactive proxy, never the object itself).
const connection = shallowRef<HubConnection | null>(null)
const isConnected = ref(false)
const progressUpdates = ref<Map<string, TransferProgressUpdate>>(new Map())
// The latest word on each track of each transfer, kept per track so an update about one track
// never overwrites what was said about another. transferId -> trackId -> state.
const trackStates = ref<Record<string, Record<string, TrackLiveState>>>({})
// Bumped whenever the server broadcasts that the transfer list changed (e.g. a new transfer
// was queued elsewhere), so list views can refresh without a manual reload.
const listChangedAt = ref(0)
// The latest change pushed for a card of a joined card set; the series page re-reads its set on it.
const cardSetUpdate = ref<CardSetProgressUpdate | null>(null)
// Bumped each time a lost connection comes back. Pushes sent while it was down are gone, so a
// page reloads what it shows once on this.
const reconnectedAt = ref(0)
let connecting: Promise<void> | null = null

// A new connection, and one SignalR rebuilt after a reconnect, is in no group, so every group a
// page joined is remembered here and joined again on each (re)connect.
const transferGroups = new Set<string>()
const cardSetGroups = new Set<string>()

// withAutomaticReconnect gives up after its last delay. From then on these start a new connection
// until it comes back or nobody wants it any more.
const RESTART_DELAYS_MS = [2_000, 5_000, 10_000, 30_000, 60_000]
let wantConnection = false
let restartAttempt = 0
let restartTimer: ReturnType<typeof setTimeout> | null = null
let lostConnection = false

function clearRestart() {
  if (restartTimer) clearTimeout(restartTimer)
  restartTimer = null
}

function scheduleRestart() {
  if (!wantConnection || restartTimer) return
  const delay = RESTART_DELAYS_MS[Math.min(restartAttempt, RESTART_DELAYS_MS.length - 1)]
  restartAttempt++
  restartTimer = setTimeout(() => {
    restartTimer = null
    void connect()
  }, delay)
}

async function rejoinGroups(conn: HubConnection) {
  const joins = [
    ...[...transferGroups].map((id) => conn.invoke('JoinTransferGroup', id)),
    ...[...cardSetGroups].map((id) => conn.invoke('JoinCardSetGroup', id)),
  ]
  const results = await Promise.allSettled(joins)
  if (results.some((r) => r.status === 'rejected')) {
    console.warn('SignalR could not rejoin every group after reconnecting')
  }
}

async function onConnectionBack(conn: HubConnection) {
  isConnected.value = true
  await rejoinGroups(conn)
  if (lostConnection) {
    lostConnection = false
    reconnectedAt.value++
  }
}

async function connect(): Promise<void> {
  wantConnection = true
  // A connection that is starting or reconnecting is already on its way; a second one would
  // replace it and orphan its groups.
  if (connection.value && connection.value.state !== HubConnectionState.Disconnected) return
  if (connecting) return connecting

  connecting = (async () => {
    const conn = new HubConnectionBuilder()
      .withUrl('/hubs/transfer')
      .withAutomaticReconnect([0, 2000, 5000, 10000, 30000])
      .configureLogging(LogLevel.Warning)
      .build()

    conn.on('TransferProgress', (update: TransferProgressUpdate) => {
      // Reassign so the deep watcher always fires, even if Map.set instrumentation misses.
      const next = new Map(progressUpdates.value)
      next.set(update.transferId, update)
      progressUpdates.value = next

      if (update.trackId && update.trackPhase) {
        trackStates.value = {
          ...trackStates.value,
          [update.transferId]: {
            ...trackStates.value[update.transferId],
            [update.trackId]: { phase: update.trackPhase, percent: update.trackPercent ?? null },
          },
        }
      }
    })
    conn.on('TransferListChanged', () => {
      listChangedAt.value = Date.now()
    })
    conn.on('CardSetProgress', (update: CardSetProgressUpdate) => {
      cardSetUpdate.value = update
    })
    // Events from a connection that has since been replaced say nothing about the current one.
    conn.onreconnecting(() => {
      if (connection.value !== conn) return
      isConnected.value = false
      lostConnection = true
    })
    conn.onreconnected(() => {
      if (connection.value !== conn) return
      void onConnectionBack(conn)
    })
    conn.onclose(() => {
      if (connection.value !== conn) return
      isConnected.value = false
      // A close asked for by disconnect() is not a lost connection.
      if (!wantConnection) return
      lostConnection = true
      scheduleRestart()
    })

    connection.value = conn
    try {
      await conn.start()
      clearRestart()
      restartAttempt = 0
      await onConnectionBack(conn)
    } catch (err) {
      console.error('SignalR connection failed:', err)
      isConnected.value = false
      lostConnection = true
      scheduleRestart()
    } finally {
      connecting = null
    }
  })()

  return connecting
}

// While a restart is waiting its turn, a join only records the group: connecting now would
// skip the backoff, and the restart joins every recorded group anyway.
async function connectUnlessWaiting() {
  if (!restartTimer) await connect()
}

function isLive() {
  return connection.value?.state === HubConnectionState.Connected
}

export function useSignalR() {
  async function joinTransfer(transferId: string) {
    await connectUnlessWaiting()
    // Recorded after connecting, so the join on connect does not send this one twice.
    transferGroups.add(transferId)
    if (isLive()) await connection.value!.invoke('JoinTransferGroup', transferId)
  }

  async function leaveTransfer(transferId: string) {
    transferGroups.delete(transferId)
    if (isLive()) await connection.value!.invoke('LeaveTransferGroup', transferId)
  }

  async function joinCardSet(cardSetId: string) {
    await connectUnlessWaiting()
    cardSetGroups.add(cardSetId)
    if (isLive()) await connection.value!.invoke('JoinCardSetGroup', cardSetId)
  }

  async function leaveCardSet(cardSetId: string) {
    cardSetGroups.delete(cardSetId)
    if (isLive()) await connection.value!.invoke('LeaveCardSetGroup', cardSetId)
  }

  /** Stops trying to restart a closed connection; the next connect or join starts again. */
  function stopReconnecting() {
    wantConnection = false
    clearRestart()
    restartAttempt = 0
  }

  async function disconnect() {
    stopReconnecting()
    if (connection.value) {
      await connection.value.stop()
      isConnected.value = false
    }
  }

  return {
    connect,
    disconnect,
    stopReconnecting,
    joinTransfer,
    leaveTransfer,
    joinCardSet,
    leaveCardSet,
    isConnected,
    reconnectedAt,
    cardSetUpdate,
    progressUpdates,
    trackStates,
    listChangedAt,
  }
}
