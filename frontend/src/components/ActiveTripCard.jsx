import { useEffect, useState } from 'react'
import { LOCATION_STALE_MS, normalizeCoordinates } from '../location'
import { paymentLabel, tripStatusClass, tripStatusLabel, unitTypeLabel } from '../labels'
import MapView from './MapView'
import TripChat from './TripChat'

// Vista del pasajero con un viaje en curso: datos del viaje, mapa con la
// posición del taxi y chat con el chofer. Reemplaza el formulario de solicitud.
export default function ActiveTripCard({
  trip,
  taxiLocation,
  currentUserId,
  latestMessage,
  loading,
  onCancel,
}) {
  const [now, setNow] = useState(() => Date.now())
  const canChat = trip.status === 'Accepted' || trip.status === 'InProgress'

  useEffect(() => {
    if (!canChat) return undefined
    const interval = window.setInterval(() => setNow(Date.now()), 15000)
    return () => window.clearInterval(interval)
  }, [canChat])

  const pickup = normalizeCoordinates(trip.pickupLatitude, trip.pickupLongitude)
  const locationUpdatedAt = taxiLocation?.updatedUtc || trip.driverLocationUpdatedUtc
  const locationUpdatedTimestamp = locationUpdatedAt ? Date.parse(locationUpdatedAt) : Number.NaN
  const locationAgeMs = Number.isFinite(locationUpdatedTimestamp)
    ? Math.max(0, now - locationUpdatedTimestamp)
    : null
  const taxiLocationIsFresh = locationAgeMs !== null && locationAgeMs <= LOCATION_STALE_MS
  const taxi = canChat && taxiLocationIsFresh
    ? normalizeCoordinates(taxiLocation?.latitude, taxiLocation?.longitude)
    : null
  const locationAgeMinutes = locationAgeMs === null ? null : Math.floor(locationAgeMs / 60000)
  const locationAgeLabel = locationAgeMinutes === 0
    ? 'menos de 1 min'
    : `${locationAgeMinutes} min`
  const hasDriver = Boolean(trip.driverName)
  const canCancel = trip.status === 'Pending' || trip.status === 'Accepted'

  const markers = [
    ...(pickup ? [{ id: 'pickup', kind: 'pickup', ...pickup, title: 'Punto de recogida' }] : []),
    ...(taxi ? [{ id: 'taxi', kind: 'taxi', ...taxi, title: trip.driverName ? `${trip.driverName} · ${trip.driverPlate || 'Taxi'}` : 'Taxi' }] : []),
  ]

  let mapHint = 'Mapa del viaje'
  if (canChat && !taxi && locationAgeMs !== null && locationAgeMs > LOCATION_STALE_MS) {
    mapHint = 'Esperando la ubicación actual del taxi…'
  } else if (canChat && !taxi) mapHint = 'Esperando la ubicación del taxi…'
  else if (trip.status === 'Pending') mapHint = 'Buscando un taxi cercano. Te avisaremos cuando un chofer acepte.'

  return (
    <section className="card active-trip" aria-labelledby="active-trip-title">
      <div className="section-heading">
        <div>
          <p className="eyebrow">Viaje en curso</p>
          <h2 id="active-trip-title">{trip.zone}</h2>
        </div>
        <span className={`status ${tripStatusClass(trip.status)}`}>{tripStatusLabel(trip.status)}</span>
      </div>

      <dl className="active-trip__details">
        <div>
          <dt>Dirección exacta</dt>
          <dd>{trip.exactAddress}</dd>
        </div>
        <div>
          <dt>Chofer</dt>
          <dd>
            {hasDriver ? `${trip.driverName}${trip.driverPlate ? ` · Placa ${trip.driverPlate}` : ''}` : 'Pendiente de asignación'}
          </dd>
        </div>
        <div>
          <dt>Pago y unidad</dt>
          <dd>{paymentLabel(trip.paymentMethod)} · {unitTypeLabel(trip.unitType)}{trip.hasPet ? ' · Con mascota' : ''}</dd>
        </div>
      </dl>

      {canChat && locationAgeMs !== null && (
        <p className="muted active-trip__hint">
          Última ubicación del taxi: hace {locationAgeLabel}
        </p>
      )}

      {markers.length > 0 || canChat ? (
        <>
          <p className="muted active-trip__hint">{mapHint}</p>
          <MapView label="Mapa del viaje: recogida y taxi" markers={markers} className="active-trip__map" />
        </>
      ) : (
        <p className="muted">Este viaje no tiene ubicación de recogida en el mapa.</p>
      )}

      {canChat && (
        <div className="active-trip__chat">
          <h3>Chat con el chofer</h3>
          <TripChat trip={trip} currentUserId={currentUserId} latestMessage={latestMessage} />
        </div>
      )}

      {canCancel && (
        <div className="button-row">
          <button type="button" className="danger" disabled={loading} onClick={() => onCancel(trip)}>
            Cancelar viaje
          </button>
        </div>
      )}
    </section>
  )
}
