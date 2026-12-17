import { useLocation } from 'react-router-dom'

/**
 * Renders the current path so tests can assert on navigation (`screen.getByTestId('location')`).
 * `data-from` carries the page a login redirect will return to.
 */
export default function LocationProbe() {
  const { pathname, state } = useLocation()
  return <output data-testid="location" data-from={(state as { from?: string } | null)?.from}>{pathname}</output>
}
