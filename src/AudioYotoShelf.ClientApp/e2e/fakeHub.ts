import type { Page, WebSocketRoute } from '@playwright/test'

// SignalR's JSON hub protocol ends every message with this record separator.
const RS = '\x1e'

export interface FakeHub {
  /** Sends a hub event, such as TransferProgress or CardSetProgress, to every open connection. */
  push(target: string, payload: unknown): void
  /** Resolves once the page has joined the named transfer or card set group. */
  joined(groupId: string): Promise<void>
}

/**
 * Stands in for /hubs/transfer: answers the negotiate call and the handshake, completes every
 * group join, and lets a test push events. The page then counts as connected, with no
 * "Live updates paused" notice.
 */
export async function fakeHub(page: Page): Promise<FakeHub> {
  const sockets: WebSocketRoute[] = []
  const groups = new Set<string>()
  const waiters: { groupId: string; resolve: () => void }[] = []

  await page.route('**/hubs/transfer/negotiate**', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({
        connectionId: 'c1',
        connectionToken: 'c1',
        negotiateVersion: 1,
        availableTransports: [{ transport: 'WebSockets', transferFormats: ['Text', 'Binary'] }],
      }),
    }),
  )

  await page.routeWebSocket(/\/hubs\/transfer/, (ws) => {
    sockets.push(ws)
    ws.onMessage((message) => {
      for (const frame of String(message).split(RS).filter(Boolean)) {
        const msg = JSON.parse(frame)
        if (msg.protocol) {
          ws.send(`{}${RS}`)
          continue
        }
        // An invocation that wants an answer: the group joins and leaves.
        if (msg.type === 1 && msg.invocationId) {
          if (String(msg.target).startsWith('Join')) {
            const groupId = String(msg.arguments[0])
            groups.add(groupId)
            for (const w of waiters.filter((x) => x.groupId === groupId)) w.resolve()
          }
          ws.send(JSON.stringify({ type: 3, invocationId: msg.invocationId, result: null }) + RS)
        }
      }
    })
  })

  return {
    push(target, payload) {
      for (const ws of sockets)
        ws.send(JSON.stringify({ type: 1, target, arguments: [payload] }) + RS)
    },
    joined(groupId) {
      if (groups.has(groupId)) return Promise.resolve()
      return new Promise((resolve) => waiters.push({ groupId, resolve }))
    },
  }
}
