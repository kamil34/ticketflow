import { useLocation } from 'react-router-dom'

/**
 * The one-time token from an e-mail link. Links carry it after '#' (…/reset-password#token=…): browsers never
 * send the fragment to a server, so the token stays out of nginx/proxy access logs and Referer headers.
 * '?token=' is still read for links sent before the change.
 */
export function useLinkToken(): string | null {
  const { hash, search } = useLocation()
  return new URLSearchParams(hash.replace(/^#/, '')).get('token') ?? new URLSearchParams(search).get('token')
}
