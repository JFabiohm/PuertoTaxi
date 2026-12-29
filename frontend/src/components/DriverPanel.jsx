import { useEffect, useRef, useState } from 'react'
import { api, hasSession } from '../api'
import { LOCATION_STALE_MS, normalizeCoordinates } from '../location'
import { driverStatusClass, driverStatusLabel } from '../labels'
import { createTaxiHubConnection, syncTripGroups } from '../realtime'
import ConnectionStatus from './ConnectionStatus'
import DriverServiceModal from './DriverServiceModal'
import Modal from './Modal'
import { AvailableRequests, CompletedTripsHistory, ServicesList } from './DriverTripLists'

export default function DriverPanel({ user, execute, section, loading }) {
  const [available, setAvailable] = useState([])
  const [mine, setMine] = useState([])
  const [loaded, setLoaded] = useState(false)
  const [status, setStatus] = useState(user.driver?.status || 'Offline')
  const [price, setPrice] = useState({})
  const [popup, setPopup] = useState(null)
  const [confirmEmergency, setConfirmEmergency] = useState(false)
  const [hubState, setHubState] = useState('disconnected')
  const [latestMessage, setLatestMessage] = useState(null)
  const [serviceTripId, setServiceTripId] = useState(null)
  const [driverLocation, setDriverLocation] = useState(null)
  const [earnings, setEarnings] = useState({
    completedTrips: 0,
    totalEarned: 0,
    completedThisMonth: 0,
    earnedThisMonth: 0,
    completedToday: 0,
    earnedToday: 0,
  })

  const connectionRef = useRef(null)
  const joinedTripsRef = useRef(new Set())
  const activeTripIdsRef = useRef([])
  const driverLocationRef = useRef(null)
  const serviceTripIdRef = useRef(serviceTripId)
  serviceTripIdRef.current = serviceTripId

  const activeTrips = mine.filter((trip) => ['Accepted', 'InProgress'].includes(trip.status))
  const completedTrips = mine
    .filter((trip) => trip.status === 'Completed')
    .sort((a, b) => new Date(b.completedAtUtc || b.createdAtUtc) - new Date(a.completedAtUtc || a.createdAtUtc))
  const hasActiveTrip = activeTrips.length > 0
  const activeTripIds = activeTrips.map((trip) => trip.id)
  const activeTripKey = activeTripIds.join(',')
  // Se busca por id para que el modal muestre datos frescos; si el servicio
  // termina o se cancela, deja de existir y el modal se cierra solo.
  const serviceTrip = activeTrips.find((trip) => trip.id === serviceTripId) || null

  async function load({ syncProfile = true } = {}) {
    try {
      const [availableTrips, myTrips, freshUser, earningsSummary] = await Promise.all([
        api.availableTrips(),
        api.trips(100),
        // Los eventos SignalR solo recargan viajes; /api/me se reserva para la
        // carga inicial, acciones propias y refrescos manuales.
        syncProfile ? api.me() : Promise.resolve(null),
        // Compatibilidad durante el despliegue: si la API todavía no expone el
        // resumen, el panel sigue funcionando y calcula con los viajes cargados.
        api.earnings().catch(() => null),
      ])
      setAvailable(availableTrips || [])
      const trips = myTrips || []
      setMine(trips)
      if (earningsSummary) {
        setEarnings(earningsSummary)
      } else {
        const completed = trips.filter((trip) => trip.status === 'Completed')
        const localDateKey = (trip) => {
          const value = trip.completedAtUtc || trip.createdAtUtc
          if (!value) return ''
          return new Date(value).toLocaleDateString('en-CA', { timeZone: 'America/Costa_Rica' })
        }
        const todayKey = new Date().toLocaleDateString('en-CA', { timeZone: 'America/Costa_Rica' })
        const monthKey = todayKey.slice(0, 7)
        const completedToday = completed.filter((trip) => localDateKey(trip) === todayKey)
        const completedThisMonth = completed.filter((trip) => localDateKey(trip).startsWith(monthKey))
        const sumPrice = (items) => items.reduce((sum, trip) => sum + (Number(trip.price) || 0), 0)
        setEarnings({
          completedTrips: completed.length,
          totalEarned: sumPrice(completed),
          completedThisMonth: completedThisMonth.length,
          earnedThisMonth: sumPrice(completedThisMonth),
          completedToday: completedToday.length,
          earnedToday: sumPrice(completedToday),
        })
      }
      // El backend cambia el estado del chofer al aceptar/iniciar/completar/cancelar
      // viajes; se sincroniza con el perfil real cuando corresponde consultarlo.
      if (freshUser?.driver?.status) setStatus(freshUser.driver.status)
    } finally {
      setLoaded(true)
    }
  }

  // También sincroniza si App actualiza el usuario (p. ej. tras /api/me).
  useEffect(() => {
    if (user.driver?.status) setStatus(user.driver.status)
  }, [user.driver?.status])

  useEffect(() => {
    execute(load)

    if (!hasSession()) return undefined

    const connection = createTaxiHubConnection()
    connectionRef.current = connection
    let disposed = false

    function reload() {
      if (disposed) return
      execute(() => load({ syncProfile: false }))
    }

    function handleEmergency(emergency) {
      if (disposed || emergency.driverId === user.id) return
      setPopup({
        title: 'Emergencia de un compañero',
        message: `${emergency.driverName} · Placa ${emergency.driverPlate}. Ubicación: ${emergency.latitude}, ${emergency.longitude}.`,
      })
    }

    function handleMessage(message) {
      if (disposed) return
      setLatestMessage(message)
    }

    function rejoinTrips() {
      if (disposed) return
      joinedTripsRef.current.clear()
      syncTripGroups(connection, joinedTripsRef, activeTripIdsRef.current)
    }

    connection.on('TripCreated', reload)
    connection.on('TripUpdated', reload)
    connection.on('Message', handleMessage)
    connection.on('EmergencyCreated', handleEmergency)

    connection.onreconnecting((error) => {
      console.warn('SignalR reconectando…', error)
      if (!disposed) setHubState('reconnecting')
    })
    connection.onreconnected(() => {
      if (disposed) return
      setHubState('connected')
      rejoinTrips()
    })
    connection.onclose((error) => {
      if (error) console.warn('SignalR cerrado con error.', error)
      joinedTripsRef.current.clear()
      if (!disposed) setHubState('disconnected')
    })

    connection.start()
      .then(() => {
        if (disposed) return
        setHubState('connected')
        rejoinTrips()
      })
      .catch((error) => {
        console.warn('No se pudo conectar al hub de tiempo real.', error)
        if (!disposed) setHubState('disconnected')
      })

    return () => {
      disposed = true
      connection.off('TripCreated', reload)
      connection.off('TripUpdated', reload)
      connection.off('Message', handleMessage)
      connection.off('EmergencyCreated', handleEmergency)
      joinedTripsRef.current.clear()
      connectionRef.current = null
      connection.stop().catch(() => undefined)
    }
  }, [])

  // Se une/sale de los grupos de viaje según cambian los viajes activos y el
  // estado de la conexión (por ejemplo, tras reconectar).
  useEffect(() => {
    activeTripIdsRef.current = activeTripIds
    syncTripGroups(connectionRef.current, joinedTripsRef, activeTripIds)
  }, [activeTripKey, hubState])

  useEffect(() => {
    if ((status !== 'Available' && !hasActiveTrip) || !navigator.geolocation) return undefined

    // Throttle: watchPosition puede disparar varias veces por segundo; enviamos
    // como máximo una actualización cada 12 s (la primera apenas llega el GPS)
    // y al final enviamos la última posición conocida.
    const MIN_SEND_INTERVAL_MS = 12000
    let lastSentAt = 0
    let pendingTimer = null
    let pendingCoords = null

    function sendPending() {
      pendingTimer = null
      if (!pendingCoords) return
      const coords = pendingCoords
      pendingCoords = null
      lastSentAt = Date.now()
      api.updateDriverLocation(coords.latitude, coords.longitude).catch(() => undefined)
    }

    const watchId = navigator.geolocation.watchPosition(
      (position) => {
        const coords = normalizeCoordinates(position.coords.latitude, position.coords.longitude)
        if (!coords) return

        const latestLocation = { ...coords, sampledAtMs: Date.now() }
        driverLocationRef.current = latestLocation
        if (serviceTripIdRef.current) setDriverLocation(latestLocation)
        pendingCoords = coords

        const elapsed = Date.now() - lastSentAt
        if (lastSentAt === 0 || elapsed >= MIN_SEND_INTERVAL_MS) {
          if (pendingTimer) {
            clearTimeout(pendingTimer)
            pendingTimer = null
          }
          sendPending()
        } else if (!pendingTimer) {
          pendingTimer = setTimeout(sendPending, MIN_SEND_INTERVAL_MS - elapsed)
        }
      },
      () => undefined,
      { enableHighAccuracy: true, maximumAge: 10000, timeout: 10000 },
    )

    return () => {
      navigator.geolocation.clearWatch(watchId)
      if (pendingTimer) clearTimeout(pendingTimer)
    }
  }, [status, hasActiveTrip])

  function openService(trip) {
    const latestLocation = driverLocationRef.current
    const isFresh = latestLocation
      && Date.now() - latestLocation.sampledAtMs <= LOCATION_STALE_MS
    setDriverLocation(isFresh ? latestLocation : null)
    setServiceTripId(trip.id)
  }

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
          const coords = normalizeCoordinates(position.coords.latitude, position.coords.longitude)
          if (!coords) throw new Error('No se pudo obtener una ubicación GPS válida.')
          await api.updateDriverLocation(coords.latitude, coords.longitude)
          const latestLocation = { ...coords, sampledAtMs: Date.now() }
          driverLocationRef.current = latestLocation
          setDriverLocation(latestLocation)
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

  const listProps = {
    loaded,
    loading,
  }

  return (
    <>
      <div className="panel-realtime">
        <ConnectionStatus state={hubState} />
      </div>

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
            onOpen={openService}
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
          onOpen={openService}
        />
      )}

      {section === 'history' && (
        <CompletedTripsHistory
          {...listProps}
          trips={completedTrips}
          earnings={earnings}
          onRefresh={() => execute(load)}
        />
      )}

      {serviceTrip && (
        <DriverServiceModal
          trip={serviceTrip}
          driverLocation={driverLocation}
          currentUserId={user.id}
          latestMessage={latestMessage}
          onClose={() => setServiceTripId(null)}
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
