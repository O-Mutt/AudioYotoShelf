import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'

// A stand-in for HubConnection that a test drives by hand: it records every invoke and lets the
// test fire the reconnecting, reconnected and close callbacks the real client would.
class FakeConnection {
  state = 'Disconnected'
  invoke = vi.fn<(method: string, id?: string) => Promise<undefined>>(async () => undefined)
  stop = vi.fn(async () => {
    this.state = 'Disconnected'
    this.closeHandler?.()
  })
  startFails = false
  private reconnectingHandler?: () => void
  private reconnectedHandler?: () => void
  private closeHandler?: () => void

  start = vi.fn(async () => {
    if (this.startFails) throw new Error('hub unreachable')
    this.state = 'Connected'
  })
  on() {}
  onreconnecting(cb: () => void) {
    this.reconnectingHandler = cb
  }
  onreconnected(cb: () => void) {
    this.reconnectedHandler = cb
  }
  onclose(cb: () => void) {
    this.closeHandler = cb
  }

  dropAndReconnect() {
    this.state = 'Reconnecting'
    this.reconnectingHandler?.()
  }
  reconnected() {
    this.state = 'Connected'
    this.reconnectedHandler?.()
  }
  close() {
    this.state = 'Disconnected'
    this.closeHandler?.()
  }
  joined(method: string) {
    return this.invoke.mock.calls.filter((c) => c[0] === method).map((c) => c[1])
  }
}

const hub = vi.hoisted(() => ({
  built: [] as FakeConnection[],
  // Whether the next connection built fails to start.
  failNext: [] as boolean[],
}))

vi.mock('@microsoft/signalr', async (importOriginal) => {
  const actual = await importOriginal<typeof import('@microsoft/signalr')>()
  class HubConnectionBuilder {
    withUrl() {
      return this
    }
    withAutomaticReconnect() {
      return this
    }
    configureLogging() {
      return this
    }
    build() {
      const conn = new FakeConnection()
      conn.startFails = hub.failNext.shift() ?? false
      hub.built.push(conn)
      return conn
    }
  }
  return { ...actual, HubConnectionBuilder }
})

// The composable keeps its connection in module state, so each test loads a fresh copy.
async function load() {
  vi.resetModules()
  const { useSignalR } = await import('@/composables/useSignalR')
  return useSignalR()
}

function latest() {
  return hub.built[hub.built.length - 1]!
}

beforeEach(() => {
  vi.useFakeTimers()
  hub.built = []
  hub.failNext = []
  vi.spyOn(console, 'error').mockImplementation(() => {})
})

afterEach(() => {
  vi.useRealTimers()
  vi.restoreAllMocks()
})

describe('useSignalR after a reconnect', () => {
  it('joins every transfer and card set group again', async () => {
    const signalR = await load()
    await signalR.joinTransfer('t-1')
    await signalR.joinTransfer('t-2')
    await signalR.joinCardSet('set-1')
    await signalR.leaveTransfer('t-2')
    const conn = latest()
    conn.invoke.mockClear()

    conn.dropAndReconnect()
    expect(signalR.isConnected.value).toBe(false)
    conn.reconnected()
    await vi.runAllTimersAsync()

    expect(signalR.isConnected.value).toBe(true)
    expect(conn.joined('JoinTransferGroup')).toEqual(['t-1'])
    expect(conn.joined('JoinCardSetGroup')).toEqual(['set-1'])
    expect(signalR.reconnectedAt.value).toBe(1)
  })

  it('does not rejoin a group that was left, and sends the leave to the hub', async () => {
    const signalR = await load()
    await signalR.joinTransfer('t-1')
    await signalR.joinCardSet('set-1')
    await signalR.leaveTransfer('t-1')
    await signalR.leaveCardSet('set-1')
    const conn = latest()
    expect(conn.joined('LeaveTransferGroup')).toEqual(['t-1'])
    expect(conn.joined('LeaveCardSetGroup')).toEqual(['set-1'])
    conn.invoke.mockClear()

    conn.dropAndReconnect()
    conn.reconnected()
    await vi.runAllTimersAsync()

    expect(conn.invoke).not.toHaveBeenCalled()
  })

  it('forgets a group left while disconnected, so the restart does not join it', async () => {
    const signalR = await load()
    await signalR.joinTransfer('t-1')
    latest().close()

    await signalR.leaveTransfer('t-1')
    await vi.advanceTimersByTimeAsync(2_000)

    expect(hub.built).toHaveLength(2)
    expect(latest().invoke).not.toHaveBeenCalled()
  })

  it('does not count the first connect as a reconnect', async () => {
    const signalR = await load()
    await signalR.connect()

    expect(signalR.isConnected.value).toBe(true)
    expect(signalR.reconnectedAt.value).toBe(0)
  })

  it('does not start a second connection while the first is reconnecting', async () => {
    const signalR = await load()
    await signalR.joinTransfer('t-1')
    latest().dropAndReconnect()

    await signalR.joinTransfer('t-2')

    expect(hub.built).toHaveLength(1)
    // Not sent now; the rejoin on reconnect sends it.
    expect(latest().joined('JoinTransferGroup')).toEqual(['t-1'])
    latest().reconnected()
    await vi.runAllTimersAsync()
    expect(latest().joined('JoinTransferGroup')).toEqual(['t-1', 't-1', 't-2'])
  })
})

describe('useSignalR after the connection closes', () => {
  it('starts a new connection with backoff and rejoins its groups', async () => {
    const signalR = await load()
    await signalR.joinTransfer('t-1')
    await signalR.joinCardSet('set-1')
    hub.failNext = [true, true]

    latest().close()
    expect(signalR.isConnected.value).toBe(false)

    // 2s, then 5s, then 10s: the first two restarts fail, the third gets through.
    await vi.advanceTimersByTimeAsync(1_999)
    expect(hub.built).toHaveLength(1)
    await vi.advanceTimersByTimeAsync(1)
    expect(hub.built).toHaveLength(2)
    await vi.advanceTimersByTimeAsync(4_999)
    expect(hub.built).toHaveLength(2)
    await vi.advanceTimersByTimeAsync(1)
    expect(hub.built).toHaveLength(3)
    expect(signalR.isConnected.value).toBe(false)
    await vi.advanceTimersByTimeAsync(10_000)
    expect(hub.built).toHaveLength(4)

    expect(signalR.isConnected.value).toBe(true)
    expect(latest().joined('JoinTransferGroup')).toEqual(['t-1'])
    expect(latest().joined('JoinCardSetGroup')).toEqual(['set-1'])
    expect(signalR.reconnectedAt.value).toBe(1)
  })

  it('waits at most 60 seconds between restarts', async () => {
    const signalR = await load()
    await signalR.connect()
    hub.failNext = Array(10).fill(true)

    latest().close()
    // 2 + 5 + 10 + 30 + 60 seconds for the first five restarts.
    await vi.advanceTimersByTimeAsync(107_000)
    expect(hub.built).toHaveLength(6)
    await vi.advanceTimersByTimeAsync(59_999)
    expect(hub.built).toHaveLength(6)
    await vi.advanceTimersByTimeAsync(1)
    expect(hub.built).toHaveLength(7)
  })

  it('keeps trying after a failed first connect', async () => {
    hub.failNext = [true]
    const signalR = await load()
    await signalR.connect()
    expect(signalR.isConnected.value).toBe(false)

    await vi.advanceTimersByTimeAsync(2_000)

    expect(hub.built).toHaveLength(2)
    expect(signalR.isConnected.value).toBe(true)
  })

  it('only records a join while a restart is waiting, so the backoff holds', async () => {
    const signalR = await load()
    await signalR.connect()
    hub.failNext = [true]
    latest().close()
    await vi.advanceTimersByTimeAsync(2_000)
    expect(hub.built).toHaveLength(2)

    await signalR.joinTransfer('t-9')
    expect(hub.built).toHaveLength(2)

    await vi.advanceTimersByTimeAsync(5_000)
    expect(hub.built).toHaveLength(3)
    expect(latest().joined('JoinTransferGroup')).toEqual(['t-9'])
  })

  it('stops restarting once asked, and starts again on the next connect', async () => {
    const signalR = await load()
    await signalR.connect()
    latest().close()

    signalR.stopReconnecting()
    await vi.advanceTimersByTimeAsync(120_000)
    expect(hub.built).toHaveLength(1)

    await signalR.connect()
    expect(hub.built).toHaveLength(2)
    expect(signalR.isConnected.value).toBe(true)
  })

  it('does not restart after disconnect', async () => {
    const signalR = await load()
    await signalR.connect()

    await signalR.disconnect()
    await vi.advanceTimersByTimeAsync(120_000)

    expect(hub.built).toHaveLength(1)
    expect(signalR.isConnected.value).toBe(false)
  })
})
