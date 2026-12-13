import { useEffect, useRef, useState } from 'react'
import { getBarcodeDetector } from './barcodeDetector'

const SCAN_INTERVAL_MS = 250
/** The same code stays in front of the camera for a while - report it once, not 4x per second. */
const REPEAT_COOLDOWN_MS = 3000

interface Props {
  onScan: (value: string) => void
  /** Pauses detection (e.g. while the previous scan is being verified). */
  paused?: boolean
}

export default function QrScanner({ onScan, paused = false }: Props) {
  const videoRef = useRef<HTMLVideoElement>(null)
  const [error, setError] = useState<string | null>(null)
  const onScanRef = useRef(onScan)
  const pausedRef = useRef(paused)
  useEffect(() => {
    onScanRef.current = onScan
    pausedRef.current = paused
  })

  useEffect(() => {
    const Detector = getBarcodeDetector()
    if (!Detector) return

    let stream: MediaStream | null = null
    let timer: number | undefined
    let cancelled = false
    let last = { value: '', at: 0 }
    const detector = new Detector({ formats: ['qr_code'] })

    const tick = async () => {
      const video = videoRef.current
      if (!cancelled && video && !pausedRef.current && video.readyState >= HTMLMediaElement.HAVE_CURRENT_DATA) {
        try {
          const [code] = await detector.detect(video)
          const now = Date.now()
          if (code?.rawValue && (code.rawValue !== last.value || now - last.at > REPEAT_COOLDOWN_MS)) {
            last = { value: code.rawValue, at: now }
            onScanRef.current(code.rawValue)
          }
        } catch { /* a frame that cannot be decoded - try the next one */ }
      }
      if (!cancelled) timer = window.setTimeout(tick, SCAN_INTERVAL_MS)
    }

    navigator.mediaDevices
      .getUserMedia({ video: { facingMode: 'environment' }, audio: false })
      .then(s => {
        if (cancelled) {
          s.getTracks().forEach(t => t.stop())
          return
        }
        stream = s
        if (videoRef.current) {
          videoRef.current.srcObject = s
          void videoRef.current.play()
        }
        void tick()
      })
      .catch((e: Error) => setError(e.name === 'NotAllowedError'
        ? 'Brak dostępu do kamery - zezwól w ustawieniach przeglądarki albo wpisz kod ręcznie.'
        : 'Nie udało się uruchomić kamery - wpisz kod ręcznie.'))

    return () => {
      cancelled = true
      window.clearTimeout(timer)
      stream?.getTracks().forEach(t => t.stop())
    }
  }, [])

  if (error) return <p className="alert error" role="alert">{error}</p>

  return (
    <div className="scanner">
      <video ref={videoRef} muted playsInline aria-label="Podgląd kamery" />
      <div className="scanner-frame" aria-hidden />
    </div>
  )
}
