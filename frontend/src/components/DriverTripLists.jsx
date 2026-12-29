import { paymentLabel, tripStatusClass, tripStatusLabel, unitTypeLabel } from '../labels'
import { openStreetMapUrl } from '../location'

const colonesFormatter = new Intl.NumberFormat('es-CR', {
  style: 'currency',
  currency: 'CRC',
  minimumFractionDigits: 0,
  maximumFractionDigits: 2,
})

// Formato de monto en colones costarricenses; los viajes viejos sin precio se
// muestran explícitamente para no hacerlos pasar por ₡0.
export function formatColones(value) {
  if (value === null || value === undefined || value === '') return 'Sin precio'
  const amount = Number(value)
  if (!Number.isFinite(amount)) return 'Sin precio'
  return colonesFormatter.format(amount)
}

function formatCompletedAt(value) {
  if (!value) return '—'
  const date = new Date(value)
  if (Number.isNaN(date.getTime())) return '—'
  return date.toLocaleString('es-CR', {
    dateStyle: 'short',
    timeStyle: 'short',
    timeZone: 'America/Costa_Rica',
  })
}

export function AvailableRequests({ available, loaded, loading, onRefresh, onAccept }) {
  return (
    <section className="card">
      <div className="section-heading">
        <div>
          <h2>Peticiones disponibles</h2>
          <p className="muted">La dirección completa aparece después de aceptar.</p>
        </div>
        <button type="button" className="outline" onClick={onRefresh} disabled={loading}>Actualizar</button>
      </div>

      {!loaded ? (
        <p className="empty" role="status">Cargando peticiones…</p>
      ) : available.length === 0 ? (
        <p className="empty">No hay peticiones disponibles.</p>
      ) : (
        <div className="trip-list">
          {available.map((trip) => {
            // La bolsa de peticiones puede venir sin coordenadas; solo se
            // enlaza el mapa cuando la API las expone.
            const mapUrl = openStreetMapUrl(trip.pickupLatitude, trip.pickupLongitude)
            return (
              <article className="trip" key={trip.id}>
                <div>
                  <strong>{trip.zone}</strong>
                  <p>{trip.exactAddress}</p>
                  <small>
                    Pago: {paymentLabel(trip.paymentMethod)} · {unitTypeLabel(trip.unitType)}
                    {trip.hasPet ? ' · Con mascota' : ''}
                  </small>
                  {mapUrl && (
                    <a className="trip-map-link" href={mapUrl} target="_blank" rel="noreferrer">
                      Ver ubicación GPS del pasajero
                    </a>
                  )}
                </div>
                <button
                  type="button"
                  className="primary"
                  disabled={loading}
                  onClick={() => onAccept(trip)}
                >
                  Aceptar
                </button>
              </article>
            )
          })}
        </div>
      )}
    </section>
  )
}

// Historial de viajes completados del chofer con el monto de cada servicio.
// El resumen (total y hoy) viene de la API, que suma todos los viajes del chofer
// aunque la lista solo muestre los más recientes.
export function CompletedTripsHistory({ trips, earnings, loaded, loading, onRefresh }) {
  const summary = earnings || {
    completedTrips: 0,
    totalEarned: 0,
    completedThisMonth: 0,
    earnedThisMonth: 0,
    completedToday: 0,
    earnedToday: 0,
  }

  return (
    <section className="card">
      <div className="section-heading">
        <div>
          <p className="eyebrow">Ganancias</p>
          <h2>Viajes realizados</h2>
          <p className="muted">Solo se suman los viajes completados con su precio.</p>
        </div>
        <button type="button" className="outline" onClick={onRefresh} disabled={loading}>
          Actualizar
        </button>
      </div>

      <div className="stats-grid driver-earnings">
        <article className="stat">
          <span>Generado este mes</span>
          <strong>{formatColones(summary.earnedThisMonth)}</strong>
        </article>
        <article className="stat">
          <span>Viajes este mes</span>
          <strong>{summary.completedThisMonth}</strong>
        </article>
        <article className="stat">
          <span>Generado hoy</span>
          <strong>{formatColones(summary.earnedToday)}</strong>
        </article>
        <article className="stat">
          <span>Viajes hoy</span>
          <strong>{summary.completedToday}</strong>
        </article>
      </div>
      <p className="muted history-note">
        El contador de este mes se reinicia automáticamente el día 1 de cada mes.
      </p>

      {!loaded ? (
        <p className="empty" role="status">Cargando viajes realizados…</p>
      ) : trips.length === 0 ? (
        <p className="empty">Aún no tienes viajes completados.</p>
      ) : (
        <>
          <p className="muted history-note">Últimos viajes completados (hasta 100).</p>
          <div className="trip-list">
            {trips.map((trip) => (
              <article className="trip" key={trip.id}>
                <div>
                  <strong>{trip.zone}</strong>
                  <p>{trip.exactAddress}</p>
                  <small>
                    Completado: {formatCompletedAt(trip.completedAtUtc || trip.createdAtUtc)}
                    {' · Pago: '}{paymentLabel(trip.paymentMethod)}
                    {trip.hasPet ? ' · Con mascota' : ''}
                  </small>
                </div>
                <div className="trip-controls">
                  <strong className="trip-price">{formatColones(trip.price)}</strong>
                  <span className={`status ${tripStatusClass(trip.status)}`}>
                    {tripStatusLabel(trip.status)}
                  </span>
                </div>
              </article>
            ))}
          </div>
        </>
      )}
    </section>
  )
}

export function ServicesList({
  trips,
  loaded,
  loading,
  price,
  onPriceChange,
  onStart,
  onComplete,
  onOpen,
}) {
  return (
    <section className="card">
      <div className="section-heading">
        <div>
          <h2>Mis servicios</h2>
          <p className="muted">Controla el estado de cada viaje.</p>
        </div>
      </div>

      {!loaded ? (
        <p className="empty" role="status">Cargando servicios…</p>
      ) : trips.length === 0 ? (
        <p className="empty">No tienes servicios activos.</p>
      ) : (
        <div className="trip-list">
          {trips.map((trip) => {
            const mapUrl = openStreetMapUrl(trip.pickupLatitude, trip.pickupLongitude)
            return (
              <article className="trip trip-column" key={trip.id}>
              <div className="trip-content">
                <strong>{trip.zone}</strong>
                <p>{trip.exactAddress}</p>
                <small>
                  Pago: {paymentLabel(trip.paymentMethod)} · {unitTypeLabel(trip.unitType)}
                  {trip.hasPet ? ' · Con mascota' : ''}
                </small>
                <span className={`status ${tripStatusClass(trip.status)}`}>{tripStatusLabel(trip.status)}</span>
                {mapUrl && (
                  <a className="trip-map-link" href={mapUrl} target="_blank" rel="noreferrer">
                    Ver ubicación GPS del pasajero
                  </a>
                )}
              </div>
              <div className="trip-actions">
                {onOpen && (trip.status === 'Accepted' || trip.status === 'InProgress') && (
                  <button
                    type="button"
                    className="secondary"
                    disabled={loading}
                    onClick={() => onOpen(trip)}
                  >
                    Ver servicio y chat
                  </button>
                )}
                {trip.status === 'Accepted' && (
                  <button
                    type="button"
                    className="secondary"
                    disabled={loading}
                    onClick={() => onStart(trip)}
                  >
                    Iniciar
                  </button>
                )}
                {trip.status === 'InProgress' && (
                  <>
                    <input
                      type="number"
                      min="0"
                      inputMode="decimal"
                      aria-label="Precio del viaje"
                      placeholder="Precio"
                      value={price[trip.id] ?? ''}
                      onChange={(event) => onPriceChange(trip.id, event.target.value)}
                      disabled={loading}
                    />
                    <button
                      type="button"
                      className="primary"
                      disabled={loading}
                      onClick={() => onComplete(trip)}
                    >
                      Completar
                    </button>
                  </>
                )}
              </div>
            </article>
            )
          })}
        </div>
      )}
    </section>
  )
}
