// Utilidades compartidas para coordenadas de recogida.
// Se aceptan números o textos numéricos; se rechazan valores vacíos, NaN,
// fuera de rango y el sentinel (0, 0) que algunos GPS devuelven sin fix.

// Centro inicial del mapa: Puntarenas, Costa Rica.
export const DEFAULT_MAP_CENTER = { latitude: 9.9763, longitude: -84.8384 }
export const DEFAULT_MAP_ZOOM = 14
export const LOCATION_STALE_MS = 5 * 60 * 1000

// Tiles de OpenStreetMap, configurables con VITE_MAP_TILE_URL. La CSP solo
// permite imágenes https, así que no se cargan scripts ni fuentes de mapas.
export const MAP_TILE_URL = import.meta.env.VITE_MAP_TILE_URL || 'https://{s}.tile.openstreetmap.org/{z}/{x}/{y}.png'
export const MAP_ATTRIBUTION = '&copy; <a href="https://www.openstreetmap.org/copyright" target="_blank" rel="noreferrer">OpenStreetMap</a>'

export function toCoordinateNumber(value) {
  if (value === null || value === undefined) return null
  if (typeof value === 'string') {
    const trimmed = value.trim().replace(',', '.')
    if (trimmed === '') return null
    const parsed = Number(trimmed)
    return Number.isFinite(parsed) ? parsed : NaN
  }
  if (typeof value !== 'number' || !Number.isFinite(value)) return NaN
  return value
}

export function isValidCoordinatePair(latitude, longitude) {
  const lat = toCoordinateNumber(latitude)
  const lng = toCoordinateNumber(longitude)
  if (lat === null || lng === null) return false
  if (!Number.isFinite(lat) || !Number.isFinite(lng)) return false
  if (lat < -90 || lat > 90 || lng < -180 || lng > 180) return false
  if (lat === 0 && lng === 0) return false
  return true
}

// Coordenadas normalizadas a números redondeados para enviar a la API.
export function normalizeCoordinates(latitude, longitude) {
  if (!isValidCoordinatePair(latitude, longitude)) return null
  const lat = Number(toCoordinateNumber(latitude))
  const lng = Number(toCoordinateNumber(longitude))
  return {
    latitude: Number(lat.toFixed(6)),
    longitude: Number(lng.toFixed(6)),
  }
}

export function openStreetMapUrl(latitude, longitude, zoom = 16) {
  const coords = normalizeCoordinates(latitude, longitude)
  if (!coords) return null
  return `https://www.openstreetmap.org/?mlat=${coords.latitude}&mlon=${coords.longitude}#map=${zoom}/${coords.latitude}/${coords.longitude}`
}
