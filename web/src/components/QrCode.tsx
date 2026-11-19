import { useMemo } from 'react'
import { encode } from 'uqr'

/*
 * Why the QR is rendered here and not by a GET /api/tickets/{id}/qr image endpoint:
 * - the signed token already reaches the owner in the tickets response, so a server image adds nothing
 *   security-wise, only one authenticated request per ticket (an <img> cannot send the Bearer header);
 * - once "Moje rezerwacje" is loaded, the codes keep working without signal - typical at a venue entrance;
 * - uqr is a tiny, dependency-free MIT encoder; we draw the matrix ourselves as one SVG <path>
 *   (no innerHTML, crisp at any size, prints well).
 */
export default function QrCode({ value, size = 168, label }: { value: string; size?: number; label: string }) {
  const { path, modules } = useMemo(() => {
    // ECC "M" (15% recovery) keeps the 67-char token at a low QR version - big modules, fast scans.
    const qr = encode(value, { ecc: 'M', border: 2 })
    let d = ''
    qr.data.forEach((row, y) => row.forEach((dark, x) => { if (dark) d += `M${x} ${y}h1v1h-1z` }))
    return { path: d, modules: qr.data.length } // includes the quiet-zone border
  }, [value])

  return (
    <svg
      className="qr"
      role="img"
      aria-label={label}
      width={size}
      height={size}
      viewBox={`0 0 ${modules} ${modules}`}
      shapeRendering="crispEdges"
    >
      {/* Always dark-on-white, also in dark mode: inverted codes are not read by every scanner. */}
      <rect width={modules} height={modules} fill="#fff" />
      <path d={path} fill="#000" />
    </svg>
  )
}
