import { useEffect, useState } from 'react'
import { LOCATION_STALE_MS, normalizeCoordinates } from '../location'
import { paymentLabel, tripStatusClass, tripStatusLabel, unitTypeLabel } from '../labels'
import MapView from './MapView'
import Modal from './Modal'
import TripChat from './TripChat'

// Detalle de un servicio asignado: dirección exacta, mapa de recogida y chat
// con el pasajero, todo en una sola ventana.
export default function DriverServiceModal({ trip, driverLocation, currentUserId, latestMessage, onClose }) {
  // Reloj que avanza cada 15 s para que la frescura de la posición se recalcule con el modal abierto.
  const [now, setNow] = useState(() => Date.now())
  useEffect(() => {
    const interval = window.setInterval(() => setNow(Date.now()), 15000)
    return () => window.clearInterval(interval)
  }, [])

  const pickup = normalizeCoordinates(trip.pickupLatitude, trip.pickupLongitude)
  const localTaxi = normalizeCoordinates(driverLocation?.latitude, driverLocation?.longitude)
  const localLocationAgeMs = Number.isFinite(driverLocation?.sampledAtMs)
    ? Math.max(0, now - driverLocation.sampledAtMs)
    : null
  const localTaxiIsFresh = localLocationAgeMs !== null && localLocationAgeMs <= LOCATION_STALE_MS
  const tripLocationTimestamp = Date.parse(trip.driverLocationUpdatedUtc)
  const tripLocationAgeMs = Number.isFinite(tripLocationTimestamp)
    ? Math.max(0, now - tripLocationTimestamp)
    : null
  const tripTaxiIsFresh = tripLocationAgeMs !== null && tripLocationAgeMs <= LOCATION_STALE_MS
  const taxi = (localTaxiIsFresh ? localTaxi : null)
    || (tripTaxiIsFresh ? normalizeCoordinates(trip.driverLatitude, trip.driverLongitude) : null)
  const markers = [
    ...(pickup ? [{ id: 'pickup', kind: 'pickup', ...pickup, title: 'Punto de recogida' }] : []),
    ...(taxi ? [{ id: 'taxi', kind: 'taxi', ...taxi, title: 'Tú' }] : []),
  ]
  const directionsUrl = pickup
    ? `https://www.google.com/maps/dir/?api=1${taxi ? `&origin=${taxi.latitude},${taxi.longitude}` : ''}&destination=${pickup.latitude},${pickup.longitude}&travelmode=driving`
    : null

  return (
    <Modal labelledBy="driver-service-title" className="service-modal" onClose={onClose}>
      <div className="modal-header">
        <div>
          <p className="eyebrow">Servicio asignado</p>
          <h2 id="driver-service-title">{trip.zone}</h2>
        </div>
        <button type="button" className="modal-close" aria-label="Cerrar servicio" onClick={onClose}>×</button>
      </div>

      <dl className="active-trip__details">
        <div>
          <dt>Dirección exacta</dt>
          <dd>{trip.exactAddress}</dd>
        </div>
        <div>
          <dt>Estado</dt>
          <dd><span className={`status ${tripStatusClass(trip.status)}`}>{tripStatusLabel(trip.status)}</span></dd>
        </div>
        <div>
          <dt>Pago y unidad</dt>
          <dd>{paymentLabel(trip.paymentMethod)} · {unitTypeLabel(trip.unitType)}{trip.hasPet ? ' · Con mascota' : ''}</dd>
        </div>
      </dl>

      {directionsUrl ? (
        <a className="primary service-modal__directions" href={directionsUrl} target="_blank" rel="noreferrer">
          Cómo llegar
        </a>
      ) : (
        <div className="service-modal__directions-unavailable">
          <button type="button" className="primary" disabled aria-describedby="driver-directions-hint">
            Cómo llegar
          </button>
          <p id="driver-directions-hint" className="muted">
            Este servicio no tiene coordenadas GPS de recogida. Usa la dirección exacta indicada arriba: {trip.exactAddress}.
          </p>
        </div>
      )}

      {markers.length > 0 ? (
        <MapView label="Mapa del servicio: punto de recogida y tu ubicación" markers={markers} className="service-modal__map" />
      ) : (
        <p className="muted">Este servicio no tiene ubicación GPS de recogida.</p>
      )}

      <div className="active-trip__chat">
        <h3>Chat con el pasajero</h3>
        <TripChat
          trip={trip}
          currentUserId={currentUserId}
          latestMessage={latestMessage}
          focusOnMount
        />
      </div>
    </Modal>
  )
}
