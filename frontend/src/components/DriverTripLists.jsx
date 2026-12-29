import { paymentLabel, tripStatusClass, tripStatusLabel, unitTypeLabel } from '../labels'
import { openStreetMapUrl } from '../location'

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
