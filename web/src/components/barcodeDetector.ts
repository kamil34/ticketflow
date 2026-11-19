// Shape Detection API - not in TypeScript's DOM lib yet (Chrome/Edge on Android, macOS; not Firefox / iOS Safari).
export interface DetectedBarcode { rawValue: string }
export interface BarcodeDetectorInstance { detect(source: CanvasImageSource): Promise<DetectedBarcode[]> }
export type BarcodeDetectorConstructor = new (options?: { formats: string[] }) => BarcodeDetectorInstance

export function getBarcodeDetector(): BarcodeDetectorConstructor | undefined {
  return (globalThis as { BarcodeDetector?: BarcodeDetectorConstructor }).BarcodeDetector
}

/** Camera scanning needs both the detector and getUserMedia (secure context: https or localhost). */
export const isScannerSupported = () =>
  getBarcodeDetector() !== undefined && typeof navigator !== 'undefined' && !!navigator.mediaDevices?.getUserMedia
