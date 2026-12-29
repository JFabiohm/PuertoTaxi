import { useEffect, useRef } from 'react'
import L from 'leaflet'
import 'leaflet/dist/leaflet.css'
import {
  DEFAULT_MAP_CENTER,
  DEFAULT_MAP_ZOOM,
  MAP_ATTRIBUTION,
  MAP_TILE_URL,
} from '../location'

// Iconos en SVG inline: la CSP no permite cargar imágenes de Leaflet.
const ICONS = {
  pickup: L.divIcon({
    className: 'map-marker map-marker--pickup',
    html: '<svg class="map-marker__svg" width="34" height="44" viewBox="0 0 34 44" aria-hidden="true" focusable="false">'
      + '<path class="map-marker__pin" d="M17 1C8.7 1 2 7.7 2 16c0 11.2 13 25.8 14.1 27a1.2 1.2 0 0 0 1.8 0C19 41.8 32 27.2 32 16 32 7.7 25.3 1 17 1Z"/>'
      + '<circle class="map-marker__dot" cx="17" cy="16" r="5.5"/>'
      + '</svg>',
    iconSize: [34, 44],
    iconAnchor: [17, 42],
    popupAnchor: [0, -38],
  }),
  taxi: L.divIcon({
    className: 'map-marker map-marker--taxi',
    html: '<svg class="map-marker__svg" width="38" height="38" viewBox="0 0 38 38" aria-hidden="true" focusable="false">'
      + '<circle class="map-marker__ring" cx="19" cy="19" r="17"/>'
      + '<path class="map-marker__car" d="M11 22.5v-4.2l2.2-4.6h13.6l2.2 4.6v4.2h-2v1.8h-2.6v-1.8h-8.8v1.8H13v-1.8z"/>'
      + '<path class="map-marker__window" d="M13.6 17.6h10.8l1.2 2.4H12.4z"/>'
      + '</svg>',
    iconSize: [38, 38],
    iconAnchor: [19, 19],
    popupAnchor: [0, -20],
  }),
}

// El texto se escribe como nodo de texto (no HTML) porque viene de la API.
function popupContent(title) {
  const node = document.createElement('span')
  node.textContent = title || ''
  return node
}

function markerKey(marker) {
  return `${marker.kind}|${marker.latitude}|${marker.longitude}|${marker.title || ''}`
}

function fitToMarkers(map, markers) {
  if (markers.length === 0) {
    map.setView([DEFAULT_MAP_CENTER.latitude, DEFAULT_MAP_CENTER.longitude], DEFAULT_MAP_ZOOM)
    return
  }
  const points = markers.map((marker) => [marker.latitude, marker.longitude])
  if (points.length === 1) {
    map.setView(points[0], 16)
    return
  }
  map.fitBounds(L.latLngBounds(points), { padding: [48, 48], maxZoom: 16 })
}

// Mapa de solo lectura con marcadores de recogida (`pickup`) y taxis (`taxi`).
// Ajusta la vista cuando cambia el conjunto de marcadores, no en cada movimiento,
// para que el mapa no salte mientras el taxi se desplaza.
export default function MapView({ markers = [], label = 'Mapa', className = '' }) {
  const containerRef = useRef(null)
  const mapRef = useRef(null)
  const layersRef = useRef(new Map())
  const markersRef = useRef(markers)
  markersRef.current = markers

  const signature = markers.map((marker) => `${marker.id}|${markerKey(marker)}`).join(';')
  const idsSignature = markers.map((marker) => marker.id).sort().join('|')

  // Crea el mapa una sola vez y lo limpia al desmontar (StrictMode).
  useEffect(() => {
    const container = containerRef.current
    if (!container) return undefined

    const map = L.map(container, {
      center: [DEFAULT_MAP_CENTER.latitude, DEFAULT_MAP_CENTER.longitude],
      zoom: DEFAULT_MAP_ZOOM,
      scrollWheelZoom: false,
    })
    mapRef.current = map
    L.tileLayer(MAP_TILE_URL, { attribution: MAP_ATTRIBUTION, maxZoom: 19 }).addTo(map)

    const layers = layersRef.current
    const rafId = window.requestAnimationFrame(() => map.invalidateSize())
    let observer = null
    if (typeof ResizeObserver !== 'undefined') {
      observer = new ResizeObserver(() => map.invalidateSize())
      observer.observe(container)
    }

    return () => {
      window.cancelAnimationFrame(rafId)
      if (observer) observer.disconnect()
      layers.clear()
      map.off()
      map.remove()
      mapRef.current = null
    }
  }, [])

  // Sincroniza marcadores existentes: crea, mueve, actualiza o quita.
  useEffect(() => {
    const map = mapRef.current
    if (!map) return

    const layers = layersRef.current
    const nextIds = new Set(markersRef.current.map((marker) => marker.id))

    for (const [id, layer] of layers) {
      if (!nextIds.has(id)) {
        map.removeLayer(layer)
        layers.delete(id)
      }
    }

    for (const marker of markersRef.current) {
      const existing = layers.get(marker.id)
      if (existing && existing.options.kind === marker.kind) {
        existing.setLatLng([marker.latitude, marker.longitude])
        existing.setPopupContent(popupContent(marker.title))
        continue
      }
      if (existing) map.removeLayer(existing)

      const layer = L.marker([marker.latitude, marker.longitude], {
        icon: ICONS[marker.kind] || ICONS.pickup,
        kind: marker.kind,
        keyboard: true,
      })
      layer.bindPopup(popupContent(marker.title))
      layer.addTo(map)
      layers.set(marker.id, layer)
    }
  }, [signature])

  // Ajusta la vista solo cuando entran o salen puntos del mapa.
  useEffect(() => {
    const map = mapRef.current
    if (map) fitToMarkers(map, markersRef.current)
  }, [idsSignature])

  function handleFit() {
    const map = mapRef.current
    if (map) fitToMarkers(map, markersRef.current)
  }

  return (
    <div className={`map-view ${className}`.trim()}>
      <div
        ref={containerRef}
        className="map-view__canvas"
        role="region"
        aria-label={label}
      />
      <div className="map-view__footer">
        <button type="button" className="outline small" onClick={handleFit}>
          Ajustar vista
        </button>
      </div>
    </div>
  )
}
