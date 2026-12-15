/** Tabs share the refresh cookie but not the access token (memory only), so they tell each other when the session changes. */
export type SessionMessage = { type: 'signed-out' } | { type: 'signed-in'; userId: string }

const NAME = 'ticketflow-session'

export function openSessionChannel(onMessage: (message: SessionMessage) => void) {
  if (typeof BroadcastChannel === 'undefined') return { post: () => {}, close: () => {} } // the other tab notices on its next 401
  const channel = new BroadcastChannel(NAME)
  channel.onmessage = (e: MessageEvent<SessionMessage>) => onMessage(e.data)
  return {
    post: (message: SessionMessage) => channel.postMessage(message),
    close: () => channel.close(),
  }
}

/** Replaced in tests: jsdom can't navigate. */
export const page = { reload: () => window.location.reload() }
