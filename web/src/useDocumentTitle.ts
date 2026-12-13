import { useEffect } from 'react'

export const APP_NAME = 'TicketFlow'

/** Sets the browser tab title for the current page (WCAG 2.4.2), e.g. "Moje bilety · TicketFlow". */
export function useDocumentTitle(title: string | null | undefined) {
  useEffect(() => {
    document.title = title ? `${title} · ${APP_NAME}` : APP_NAME
  }, [title])
}
