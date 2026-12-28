import { useEffect, useId, useRef, useState } from 'react'
import L from 'leaflet'
import 'leaflet/dist/leaflet.css'
import {
  DEFAULT_MAP_CENTER,
  DEFAULT_MAP_ZOOM,
  formatCoordinates,
  isValidCoordinatePair,
  normalizeCoordinates,
  toCoordinateNumber,
} from '../location'

// URL de tiles configurable; por defecto se usan los tiles públicos de
// OpenStreetMap. La CSP permite imágenes https sin CDN de scripts ni fuentes.
const TILE_URL = import.meta.env.VITE_MAP_TILE_URL || 'https://{s}.tile.openstreetmap.org/{z}/{x}/{y}.png'
const ATTRIBUTION = '&copy; <a href="https://www.openstreetmap.org/copyright" target="_blank" rel="noreferrer">OpenStreetMap</a>'

// Pin propio con SVG inline para no depender de las imágenes del paquete
// (la CSP solo permite imágenes propias, data: y https).
const PIN_ICON = L.divIcon({
  className: 'location-pin',
  html: '<svg class="location-pin__svg" width="34" height="44" viewBox="0 0 34 44" aria-hidden="true" focusable="false">'
    + '<path class="location-pin__shape" d="M17 1C8.7 1 2 7.7 2 16c0 11.2 13 25.8 14.1 27a1.2 1.2 0 0 0 1.8 0C19 41.8 32 27.2 32 16 32 7.7 25.3 1 17 1Z"/>'
    + '<circle class="location-pin__dot" cx="17" cy="16" r="5.5"/>'
    + '</svg>',
  iconSize: [34, 44],
  iconAnchor: [17, 42],
  popupAnchor: [0, -38],
})

function prefersReducedMotion() {
  return typeof window !== 'undefined'
    && typeof window.matchMedia === 'function'
    && window.matchMedia('(prefers-reduced-motion: reduce)').matches
}

function coordinatesKey(latitude, longitude) {
  if (!isValidCoordinatePair(latitude, longitude)) return ''
  const coords = normalizeCoordinates(latitude, longitude)
  return `${coords.latitude},${coords.longitude}`
}

// Selector de ubicación de recogida: mapa Leaflet/OpenStreetMap, GPS del
// navegador y campos numéricos sincronizados como alternativa de teclado.
export default function LocationPicker({
  latitude = null,
  longitude = null,
  onChange,
  disabled = false,
  errorId,
}) {
  const titleId = useId()
  const hintId = useId()
  const containerRef = useRef(null)
  const mapRef = useRef(null)
  const markerRef = useRef(null)
  const onChangeRef = useRef(onChange)
  const disabledRef = useRef(disabled)
  const mountedRef = useRef(true)
  // Última coordenada emitida por este componente; permite distinguir cambios
  // externos (reset del viaje) de los que el propio mapa/GPS ya reflejan.
  const lastEmittedRef = useRef(undefined)
  // Marca si el próximo cambio de selectionKey viene de fuera (padre/reset)
  // para recentrar el mapa; el efecto de sincronización lo calcula antes de
  // actualizar lastEmittedRef y el efecto del marcador lo consume.
  const externalChangeRef = useRef(false)

  const hasLocation = isValidCoordinatePair(latitude, longitude)
  const coords = hasLocation ? normalizeCoordinates(latitude, longitude) : null
  const selectionKey = coords ? `${coords.latitude},${coords.longitude}` : ''

  const [latText, setLatText] = useState(() => (coords ? String(coords.latitude) : ''))
  const [lngText, setLngText] = useState(() => (coords ? String(coords.longitude) : ''))
  const [message, setMessage] = useState(null)
  const [geoLoading, setGeoLoading] = useState(false)

  const initialCoordsRef = useRef(coords)

  onChangeRef.current = onChange
  disabledRef.current = disabled

  function emitChange(next) {
    const normalized = next ? normalizeCoordinates(next.latitude, next.longitude) : null
    lastEmittedRef.current = normalized ? `${normalized.latitude},${normalized.longitude}` : ''
    onChangeRef.current?.(normalized || { latitude: null, longitude: null })
  }

  // Sincroniza los campos solo ante cambios externos (carga inicial, reset tras
  // enviar el viaje); las ediciones locales conservan el texto tal cual.
  useEffect(() => {
    if (selectionKey === lastEmittedRef.current) {
      externalChangeRef.current = false
      return
    }
    externalChangeRef.current = true
    lastEmittedRef.current = selectionKey
    if (coords) {
      setLatText(String(coords.latitude))
      setLngText(String(coords.longitude))
    } else {
      setLatText('')
      setLngText('')
    }
    setMessage(null)
  }, [selectionKey])

  useEffect(() => {
    mountedRef.current = true
    return () => { mountedRef.current = false }
  }, [])

  // Crea el mapa una sola vez; limpia por completo al desmontar (StrictMode).
  useEffect(() => {
    const container = containerRef.current
    if (!container) return undefined

    const initial = initialCoordsRef.current
    const map = L.map(container, {
      center: initial
        ? [initial.latitude, initial.longitude]
        : [DEFAULT_MAP_CENTER.latitude, DEFAULT_MAP_CENTER.longitude],
      zoom: initial ? Math.max(DEFAULT_MAP_ZOOM, 15) : DEFAULT_MAP_ZOOM,
      scrollWheelZoom: false,
      keyboard: true,
    })
    mapRef.current = map

    L.tileLayer(TILE_URL, { attribution: ATTRIBUTION, maxZoom: 19 }).addTo(map)

    map.on('click', (event) => {
      if (disabledRef.current) return
      const next = normalizeCoordinates(event.latlng.lat, event.latlng.lng)
      if (!next) return
      setLatText(String(next.latitude))
      setLngText(String(next.longitude))
      setMessage(null)
      emitChange(next)
    })

    const rafId = window.requestAnimationFrame(() => map.invalidateSize())
    let observer = null
    if (typeof ResizeObserver !== 'undefined') {
      observer = new ResizeObserver(() => map.invalidateSize())
      observer.observe(container)
    }

    return () => {
      window.cancelAnimationFrame(rafId)
      if (observer) observer.disconnect()
      map.off()
      map.remove()
      mapRef.current = null
      markerRef.current = null
    }
  }, [])

  // Actualiza el marcador sin recrear el mapa cuando cambian las coordenadas.
  useEffect(() => {
    const map = mapRef.current
    if (!map) return
    const externalChange = externalChangeRef.current
    externalChangeRef.current = false

    if (!selectionKey) {
      if (markerRef.current) {
        map.removeLayer(markerRef.current)
        markerRef.current = null
      }
      if (externalChange) {
        map.setView([DEFAULT_MAP_CENTER.latitude, DEFAULT_MAP_CENTER.longitude], DEFAULT_MAP_ZOOM, {
          animate: !prefersReducedMotion(),
        })
      }
      return
    }

    const [lat, lng] = selectionKey.split(',').map(Number)
    if (markerRef.current) {
      markerRef.current.setLatLng([lat, lng])
      if (externalChange) {
        map.setView([lat, lng], Math.max(map.getZoom(), 15), { animate: !prefersReducedMotion() })
      }
    } else {
      const marker = L.marker([lat, lng], {
        icon: PIN_ICON,
        // Leaflet no crea el handler `dragging` si nace con draggable:false;
        // se crea siempre arrastrable y se desactiva de inmediato si está disabled.
        draggable: true,
        title: 'Ubicación de recogida',
        keyboard: false,
      })
      if (disabledRef.current) marker.dragging?.disable()
      marker.on('dragend', () => {
        const position = marker.getLatLng()
        const next = normalizeCoordinates(position.lat, position.lng)
        if (!next) return
        setLatText(String(next.latitude))
        setLngText(String(next.longitude))
        setMessage(null)
        emitChange(next)
      })
      marker.addTo(map)
      markerRef.current = marker
    }

    if (markerRef.current.dragging) {
      if (disabledRef.current) markerRef.current.dragging.disable()
      else markerRef.current.dragging.enable()
    }
  }, [selectionKey])

  useEffect(() => {
    const marker = markerRef.current
    if (!marker?.dragging) return
    if (disabled) marker.dragging.disable()
    else marker.dragging.enable()
  }, [disabled])

  function handleUseLocation() {
    if (disabled || geoLoading) return
    if (typeof navigator === 'undefined' || !navigator.geolocation) {
      setMessage({ type: 'error', text: 'Este navegador no permite obtener tu ubicación. Marca el punto en el mapa.' })
      return
    }

    setGeoLoading(true)
    setMessage(null)

    navigator.geolocation.getCurrentPosition(
      (position) => {
        if (!mountedRef.current) return
        setGeoLoading(false)
        const next = normalizeCoordinates(position.coords.latitude, position.coords.longitude)
        if (!next) {
          setMessage({ type: 'error', text: 'El GPS devolvió una ubicación no válida. Marca el punto en el mapa.' })
          return
        }
        setLatText(String(next.latitude))
        setLngText(String(next.longitude))
        setMessage({ type: 'success', text: 'Ubicación actualizada con tu GPS.' })
        emitChange(next)
        const map = mapRef.current
        if (map) {
          map.setView([next.latitude, next.longitude], Math.max(map.getZoom(), 16), {
            animate: !prefersReducedMotion(),
          })
        }
      },
      (error) => {
        if (!mountedRef.current) return
        setGeoLoading(false)
        let text = 'No se pudo obtener tu ubicación. Marca el punto en el mapa.'
        if (error?.code === 1) {
          text = 'No se permitió el acceso a tu ubicación. Activa el permiso en el navegador o marca el punto en el mapa.'
        } else if (error?.code === 2) {
          text = 'Tu ubicación no está disponible en este momento. Marca el punto en el mapa.'
        } else if (error?.code === 3) {
          text = 'Se agotó el tiempo para obtener tu ubicación. Intenta de nuevo o marca el punto en el mapa.'
        }
        setMessage({ type: 'error', text })
      },
      { enableHighAccuracy: true, timeout: 10000, maximumAge: 0 },
    )
  }

  function handleManualChange(field, value) {
    const nextLatText = field === 'latitude' ? value : latText
    const nextLngText = field === 'longitude' ? value : lngText
    if (field === 'latitude') setLatText(value)
    else setLngText(value)

    const parsedLat = toCoordinateNumber(nextLatText)
    const parsedLng = toCoordinateNumber(nextLngText)

    if (parsedLat === null && parsedLng === null) {
      setMessage(null)
      emitChange(null)
      return
    }

    if (!isValidCoordinatePair(nextLatText, nextLngText)) {
      // Entrada parcial o inválida: no conservar coordenadas viejas ocultas.
      setMessage(null)
      emitChange(null)
      return
    }

    const next = normalizeCoordinates(nextLatText, nextLngText)
    setMessage(null)
    emitChange(next)
    const map = mapRef.current
    if (map) {
      map.setView([next.latitude, next.longitude], Math.max(map.getZoom(), 15), {
        animate: !prefersReducedMotion(),
      })
    }
  }

  function validateManual() {
    const parsedLat = toCoordinateNumber(latText)
    const parsedLng = toCoordinateNumber(lngText)

    if (parsedLat === null && parsedLng === null) {
      setMessage(null)
      return
    }
    if (parsedLat === null || parsedLng === null) {
      setMessage({ type: 'error', text: 'Completa latitud y longitud para fijar la ubicación.' })
      return
    }
    if (!Number.isFinite(parsedLat) || !Number.isFinite(parsedLng)) {
      setMessage({ type: 'error', text: 'Escribe coordenadas numéricas válidas.' })
      return
    }
    if (parsedLat < -90 || parsedLat > 90 || parsedLng < -180 || parsedLng > 180) {
      setMessage({ type: 'error', text: 'Las coordenadas están fuera de rango (latitud -90 a 90, longitud -180 a 180).' })
      return
    }
    if (parsedLat === 0 && parsedLng === 0) {
      setMessage({ type: 'error', text: 'La ubicación 0, 0 no es válida. Marca un punto real en el mapa.' })
      return
    }
    setMessage(null)
  }

  function handleClear() {
    if (disabled) return
    setLatText('')
    setLngText('')
    setMessage(null)
    emitChange(null)
  }

  const showClear = hasLocation || latText.trim() !== '' || lngText.trim() !== ''

  return (
    <div
      className="location-picker"
      role="group"
      aria-labelledby={titleId}
      aria-describedby={errorId ? `${hintId} ${errorId}` : hintId}
    >
      <p id={titleId} className="location-picker__title">Ubicación de recogida</p>
      <p id={hintId} className="help-text">
        Toca el mapa o arrastra el marcador para fijar el punto de recogida.
        También puedes usar tu ubicación actual o escribir las coordenadas.
      </p>

      <div
        ref={containerRef}
        className={disabled ? 'location-picker__map is-disabled' : 'location-picker__map'}
        role="region"
        aria-label="Mapa para elegir la ubicación de recogida"
        aria-disabled={disabled || undefined}
      />

      <div className="location-picker__actions">
        <button
          type="button"
          className="secondary"
          onClick={handleUseLocation}
          disabled={disabled || geoLoading}
        >
          {geoLoading ? 'Obteniendo ubicación…' : 'Usar mi ubicación'}
        </button>
        {showClear && (
          <button
            type="button"
            className="outline"
            onClick={handleClear}
            disabled={disabled}
          >
            Quitar ubicación
          </button>
        )}
      </div>

      <p className="location-picker__status" aria-live="polite">
        {hasLocation
          ? `Ubicación seleccionada: ${formatCoordinates(latitude, longitude)}`
          : 'Sin ubicación seleccionada.'}
      </p>

      {message && (
        <p
          className={message.type === 'error' ? 'location-picker__message is-error' : 'location-picker__message is-success'}
          role={message.type === 'error' ? 'alert' : 'status'}
        >
          {message.text}
        </p>
      )}

      <div className="location-picker__manual">
        <label>
          Latitud
          <input
            type="text"
            inputMode="decimal"
            autoComplete="off"
            placeholder="9.976300"
            value={latText}
            onChange={(event) => handleManualChange('latitude', event.target.value)}
            onBlur={validateManual}
            disabled={disabled}
          />
        </label>
        <label>
          Longitud
          <input
            type="text"
            inputMode="decimal"
            autoComplete="off"
            placeholder="-84.838400"
            value={lngText}
            onChange={(event) => handleManualChange('longitude', event.target.value)}
            onBlur={validateManual}
            disabled={disabled}
          />
        </label>
      </div>
    </div>
  )
}
