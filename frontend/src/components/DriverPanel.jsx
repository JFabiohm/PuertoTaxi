import { useEffect, useState } from 'react'
import { HubConnectionBuilder, LogLevel } from '@microsoft/signalr'
import { api, API_URL, hasSession } from '../api'
import { driverStatusClass, driverStatusLabel } from '../labels'
import Modal from './Modal'
import { AvailableRequests, ServicesList } from './DriverTripLists'

export default function DriverPanel({ user, execute, section, loading }) {
  const [available, setAvailable] = useState([])
  const [mine, setMine] = useState([])
  const [loaded, setLoaded] = useState(false)
  const [status, setStatus] = useState(user.driver?.status || 'Offline')
  const [price, setPrice] = useState({})
  const [popup, setPopup] = useState(null)
  const [confirmEmergency, setConfirmEmergency] = useState(false)

  async function load() {
    try {
      const [availableTrips, myTrips] = await Promise.all([api.availableTrips(), api.trips()])
      setAvailable(availableTrips || [])
      setMine(myTrips || [])
    } finally {
      setLoaded(true)
    }
  }

  useEffect(() => {
    execute(load)

    if (!hasSession()) return undefined

    const connection = new HubConnectionBuilder()
      // La cookie HttpOnly se envía sola en el handshake; sin token en la URL.
      .withUrl(`${API_URL}/hubs/taxi`, { withCredentials: true })
      .withAutomaticReconnect()
      .configureLogging(LogLevel.Warning)
      .build()

    function handleEmergency(emergency) {
      if (emergency.driverId === user.id) return
      setPopup({
        title: 'Emergencia de un compañero',
        message: `${emergency.driverName} · Placa ${emergency.driverPlate}. Ubicación: ${emergency.latitude}, ${emergency.longitude}.`,
      })
    }

    connection.on('TripCreated', load)
    connection.on('EmergencyCreated', handleEmergency)
    connection.start().catch(() => undefined)

    return () => {
      connection.off('TripCreated', load)
      connection.off('EmergencyCreated', handleEmergency)
      connection.stop().catch(() => undefined)
    }
  }, [])

  useEffect(() => {
    if (status !== 'Available' || !navigator.geolocation) return undefined

    const watchId = navigator.geolocation.watchPosition(
      (position) => {
        api.updateDriverLocation(position.coords.latitude, position.coords.longitude).catch(() => undefined)
      },
      () => undefined,
      { enableHighAccuracy: true, maximumAge: 10000, timeout: 10000 },
    )

    return () => navigator.geolocation.clearWatch(watchId)
  }, [status])

  async function updateStatus(nextStatus) {
    await execute(async () => {
      await api.updateDriverStatus(nextStatus)
      setStatus(nextStatus)
      await load()
    })
  }

  async function useLocation() {
    if (!navigator.geolocation) {
      await execute(async () => { throw new Error('Este navegador no permite ubicación.') })
      return
    }

    navigator.geolocation.getCurrentPosition(
      (position) => {
        execute(async () => {
          await api.updateDriverLocation(position.coords.latitude, position.coords.longitude)
          setPopup({ title: 'Ubicación actualizada', message: 'Tu ubicación fue enviada correctamente a la central.' })
        })
      },
      () => execute(async () => { throw new Error('No se pudo obtener la ubicación.') }),
      { enableHighAccuracy: true, timeout: 10000 },
    )
  }

  async function runAction(run) {
    await execute(async () => {
      await run()
      await load()
    })
  }

  // Obtiene la ubicación real del dispositivo como Promesa; nunca inventa coordenadas.
  function requestEmergencyLocation() {
    if (!navigator.geolocation) {
      return Promise.reject(new Error('No se pudo obtener tu ubicación. Llama al 9-1-1.'))
    }

    return new Promise((resolve, reject) => {
      navigator.geolocation.getCurrentPosition(
        (position) => resolve({
          latitude: position.coords.latitude,
          longitude: position.coords.longitude,
        }),
        () => reject(new Error('No se pudo obtener tu ubicación. Llama al 9-1-1.')),
        { enableHighAccuracy: true, timeout: 10000 },
      )
    })
  }

  function isValidEmergencyLocation({ latitude, longitude }) {
    const inRange = Number.isFinite(latitude) && Number.isFinite(longitude)
      && latitude >= -90 && latitude <= 90
      && longitude >= -180 && longitude <= 180
    const notSentinel = !(latitude === 0 && longitude === 0)
    return inRange && notSentinel
  }

  // Confirmado por el chofer: pide GPS real y recién entonces envía la alerta.
  async function sendEmergency() {
    setConfirmEmergency(false)

    await execute(async () => {
      const location = await requestEmergencyLocation()
      if (!isValidEmergencyLocation(location)) {
        throw new Error('No se pudo obtener tu ubicación. Llama al 9-1-1.')
      }

      // Sin tripId: el backend asocia por consulta fresca el viaje activo del
      // chofer (o null). Evita enviar un viaje obsoleto desde `mine`.
      try {
        await api.triggerEmergency({
          latitude: location.latitude,
          longitude: location.longitude,
          tripId: null,
          note: 'Alerta activada desde el panel',
        })
      } catch (reason) {
        const base = (reason?.message || 'No se pudo enviar la alerta.').trim()
        const message = base.includes('9-1-1') ? base : `${base} Llama al 9-1-1.`
        throw new Error(message)
      }

      setPopup({
        title: '10-33 activado',
        message: 'La alerta fue enviada a la central con tu ubicación actual.',
      })
    })
  }

  function completeTrip(trip) {
    const rawPrice = price[trip.id]
    const numericPrice = rawPrice === '' || rawPrice === undefined ? null : Number(rawPrice)
    return runAction(() => api.completeTrip(trip.id, Number.isFinite(numericPrice) ? numericPrice : null))
  }

  const activeTrips = mine.filter((trip) => ['Accepted', 'InProgress'].includes(trip.status))

  const listProps = {
    loaded,
    loading,
  }

  return (
    <>
      {section === 'home' && (
        <section className="card driver-summary">
          <div>
            <p className="eyebrow">Panel del chofer</p>
            <h2>{user.fullName || 'Chofer'}</h2>
            <p className="muted">Gestiona tu disponibilidad y los servicios asignados.</p>
          </div>
          <div className="driver-controls">
            <span className={`status ${driverStatusClass(status)}`}>{driverStatusLabel(status)}</span>
            <button
              type="button"
              className="primary"
              disabled={loading}
              onClick={() => updateStatus(status === 'Available' ? 'Offline' : 'Available')}
            >
              {status === 'Available' ? 'Desconectarse' : 'Ponerse disponible'}
            </button>
            <button type="button" className="outline" disabled={loading} onClick={useLocation}>
              Actualizar ubicación
            </button>
            <button
              type="button"
              className="danger"
              disabled={loading}
              onClick={() => setConfirmEmergency(true)}
            >
              Activar 10-33
            </button>
          </div>
        </section>
      )}

      {section === 'profile' && (
        <section className="card">
          <p className="eyebrow">Cuenta</p>
          <h2>Mi perfil</h2>
          <p className="muted">Sesión activa para {user.fullName || user.email}.</p>
          <p><strong>Estado:</strong> {driverStatusLabel(status)}</p>
        </section>
      )}

      {section === 'home' && (
        <div className="layout layout--two driver-layout">
          <AvailableRequests
            {...listProps}
            available={available}
            onRefresh={() => execute(load)}
            onAccept={(trip) => runAction(() => api.acceptTrip(trip.id))}
          />
          <ServicesList
            {...listProps}
            trips={activeTrips}
            price={price}
            onPriceChange={(id, value) => setPrice((current) => ({ ...current, [id]: value }))}
            onStart={(trip) => runAction(() => api.startTrip(trip.id))}
            onComplete={completeTrip}
          />
        </div>
      )}

      {section === 'requests' && (
        <AvailableRequests
          {...listProps}
          available={available}
          onRefresh={() => execute(load)}
          onAccept={(trip) => runAction(() => api.acceptTrip(trip.id))}
        />
      )}

      {section === 'services' && (
        <ServicesList
          {...listProps}
          trips={activeTrips}
          price={price}
          onPriceChange={(id, value) => setPrice((current) => ({ ...current, [id]: value }))}
          onStart={(trip) => runAction(() => api.startTrip(trip.id))}
          onComplete={completeTrip}
        />
      )}

      {confirmEmergency && (
        <Modal
          role="alertdialog"
          labelledBy="emergency-confirm-title"
          describedBy="emergency-confirm-desc"
          className="alert-modal"
          onClose={() => setConfirmEmergency(false)}
        >
          <div className="modal-header">
            <div>
              <p className="eyebrow">Emergencia 10-33</p>
              <h2 id="emergency-confirm-title">¿Activar 10-33?</h2>
            </div>
            <button
              type="button"
              className="modal-close"
              aria-label="Cerrar"
              onClick={() => setConfirmEmergency(false)}
            >
              ×
            </button>
          </div>
          <p id="emergency-confirm-desc" className="muted">
            Se enviará una emergencia real a la central con tu ubicación actual.
          </p>
          <div className="button-row">
            <button
              type="button"
              className="outline"
              data-autofocus
              onClick={() => setConfirmEmergency(false)}
            >
              Cancelar
            </button>
            <button type="button" className="danger" disabled={loading} onClick={sendEmergency}>
              Sí, activar 10-33
            </button>
          </div>
        </Modal>
      )}

      {popup && (
        <Modal role="alertdialog" labelledBy="driver-popup-title" className="alert-modal" onClose={() => setPopup(null)}>
          <div className="modal-header">
            <div>
              <p className="eyebrow">Central de Un Taxi Rojo</p>
              <h2 id="driver-popup-title">{popup.title}</h2>
            </div>
            <button type="button" className="modal-close" aria-label="Cerrar" onClick={() => setPopup(null)}>×</button>
          </div>
          <p className="muted">{popup.message}</p>
          <div className="button-row">
            <button type="button" className="primary" data-autofocus onClick={() => setPopup(null)}>Aceptar</button>
          </div>
        </Modal>
      )}
    </>
  )
}
