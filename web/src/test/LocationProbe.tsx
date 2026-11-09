import { useLocation } from 'react-router-dom'

/** Renders the current path so tests can assert on navigation (`screen.getByTestId('location')`). */
export default function LocationProbe() {
  return <output data-testid="location">{useLocation().pathname}</output>
}
