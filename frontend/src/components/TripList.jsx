import { paymentLabel, tripStatusClass, tripStatusLabel } from '../labels'
import { openStreetMapUrl } from '../location'

export default function TripList({
  trips = [],
  loaded = true,
  loading = false,
  onCancel,
  onChat,
}) {
  if (!loaded) return <p className="empty" role="status">Cargando viajes…</p>
  if (trips.length === 0) return <p className="empty">No hay viajes para mostrar.</p>

  return (
    <div className="trip-list">
      {trips.map((item) => {
        const canCancel = item.status === 'Pending' || item.status === 'Accepted'
        const canChat = item.status === 'Accepted' || item.status === 'InProgress'
        const hasActions = (canChat && onChat) || (canCancel && onCancel)
        const mapUrl = openStreetMapUrl(item.pickupLatitude, item.pickupLongitude)

        return (
          <article className="trip" key={item.id}>
            <div>
              <strong>{item.zone}</strong>
              <p>{item.exactAddress}</p>
              <small>
                {item.driverName ? `Chofer: ${item.driverName}` : 'Chofer pendiente'}
                {item.driverPlate ? ` · Placa: ${item.driverPlate}` : ''}
                {item.paymentMethod ? ` · Pago: ${paymentLabel(item.paymentMethod)}` : ''}
              </small>
              {mapUrl && (
                <a className="trip-map-link" href={mapUrl} target="_blank" rel="noreferrer">
                  Ver ubicación en mapa
                </a>
              )}
            </div>
            <div className="trip-controls">
              <span className={`status ${tripStatusClass(item.status)}`}>{tripStatusLabel(item.status)}</span>
              {hasActions && (
                <div className="trip-actions">
                  {canChat && onChat && (
                    <button
                      type="button"
                      className="secondary small"
                      disabled={loading}
                      onClick={() => onChat(item)}
                    >
                      Abrir chat
                    </button>
                  )}
                  {canCancel && onCancel && (
                    <button
                      type="button"
                      className="danger small"
                      disabled={loading}
                      onClick={() => onCancel(item)}
                    >
                      Cancelar viaje
                    </button>
                  )}
                </div>
              )}
            </div>
          </article>
        )
      })}
    </div>
  )
}
