import { act, render, screen } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import Countdown from './Countdown'

describe('Countdown', () => {
  beforeEach(() => {
    vi.useFakeTimers()
    vi.setSystemTime(new Date('2030-01-01T12:00:00Z'))
  })
  afterEach(() => { vi.useRealTimers() })

  const tick = (ms: number) => act(() => { vi.advanceTimersByTime(ms) })

  it('formats the remaining time as mm:ss and turns urgent under a minute', () => {
    render(<Countdown until="2030-01-01T12:01:05Z" />)
    const timer = screen.getByText('⏱ 01:05')
    expect(timer).not.toHaveClass('urgent')

    tick(6_000)
    expect(timer).toHaveTextContent('⏱ 00:59')
    expect(timer).toHaveClass('urgent')
  })

  it('stops at 00:00 and calls onElapsed once', () => {
    const onElapsed = vi.fn()
    render(<Countdown until="2030-01-01T12:00:03Z" onElapsed={onElapsed} />)

    tick(2_000)
    expect(onElapsed).not.toHaveBeenCalled()

    tick(1_000)
    expect(screen.getByText('⏱ 00:00')).toBeInTheDocument()
    expect(onElapsed).toHaveBeenCalledOnce()

    tick(5_000)
    expect(screen.getByText('⏱ 00:00')).toBeInTheDocument()
    expect(onElapsed).toHaveBeenCalledOnce()
  })

  it('is a non-live timer and announces only the last minute, once', () => {
    render(<Countdown until="2030-01-01T12:01:02Z" />)
    expect(screen.getByRole('timer')).toHaveAccessibleName('Czas na płatność: 1 min 2 s')
    expect(screen.getByRole('timer')).not.toHaveAttribute('aria-live')
    expect(screen.getByRole('status')).toBeEmptyDOMElement()

    tick(2_000)
    expect(screen.getByRole('status')).toBeEmptyDOMElement()
    tick(1_000)
    expect(screen.getByRole('status')).toHaveTextContent('Została mniej niż minuta na płatność.')
    tick(10_000)
    expect(screen.getByRole('status')).toHaveTextContent('Została mniej niż minuta na płatność.') // same text, not re-read
  })
})
