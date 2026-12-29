import { useEffect, useRef, useState } from 'react'
import { api, clearSession, getStoredUser, hasSession, saveSession } from './api'
import { normalizeCoordinates } from './location'
import { createTaxiHubConnection, syncTripGroups } from './realtime'
import AdminPanel from './components/AdminPanel'
import Brand from './components/Brand'
import ConnectionStatus from './components/ConnectionStatus'
import DriverPanel from './components/DriverPanel'
import Feedback from './components/Feedback'
import ActiveTripCard from './components/ActiveTripCard'
import Modal from './components/Modal'
import TripChatModal from './components/TripChatModal'
import TripList from './components/TripList'
import TripRequestForm from './components/TripRequestForm'

const emptyTrip = {
  zone: 'Puntarenas Centro',
  exactAddress: '',
  pickupLatitude: null,
  pickupLongitude: null,
  paymentMethod: 'Sinpe',
  hasPet: false,
  mariaStyle: 'TIQUETE Y FECHA AL DIA',
  unitType: 'CUALQUIERA',
}

const emptyEmergency = { description: '', latitude: 0, longitude: 0 }

function App() {
  const [user, setUser] = useState(() => getStoredUser())
  const [trips, setTrips] = useState([])
  const [tripsLoaded, setTripsLoaded] = useState(false)
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')
  const [loading, setLoading] = useState(false)
  const [authKind, setAuthKind] = useState('staff')
  const [authOpen, setAuthOpen] = useState(false)
  const [publicSection, setPublicSection] = useState('home')
  const [section, setSection] = useState('home')
  const [trip, setTrip] = useState(emptyTrip)
  const [emergency, setEmergency] = useState(emptyEmergency)
  const [login, setLogin] = useState({ email: '', password: '' })
  const [otp, setOtp] = useState({ phone: '', code: '', devCode: '' })
  const [tripToCancel, setTripToCancel] = useState(null)
  const [cancelReason, setCancelReason] = useState('')
  const [chatTrip, setChatTrip] = useState(null)
  const [latestMessage, setLatestMessage] = useState(null)
  const [passengerHubState, setPassengerHubState] = useState('disconnected')
  // Última posición del taxi por viaje, recibida por SignalR mientras está en curso.
  const [taxiLocations, setTaxiLocations] = useState({})
  const taxiLocationsRef = useRef({})
  const tripsRef = useRef(trips)
  tripsRef.current = trips
  const skipTripsLoadRef = useRef(false)
  const sessionCheckedRef = useRef(false)
  const passengerConnectionRef = useRef(null)
  const passengerJoinedRef = useRef(new Set())

  function recordTaxiLocation(tripId, latitude, longitude, updatedUtc, compareTripTimestamp = true) {
    const position = normalizeCoordinates(latitude, longitude)
    const updatedTimestamp = Date.parse(updatedUtc)
    if (!position || !Number.isFinite(updatedTimestamp)) return false

    const key = String(tripId)
    const storedTimestamp = Date.parse(taxiLocationsRef.current[key]?.updatedUtc)
    const tripTimestamp = compareTripTimestamp
      ? Date.parse(tripsRef.current.find((item) => String(item.id) === key)?.driverLocationUpdatedUtc)
      : Number.NaN
    const newestTimestamp = Math.max(
      Number.isFinite(storedTimestamp) ? storedTimestamp : Number.NEGATIVE_INFINITY,
      Number.isFinite(tripTimestamp) ? tripTimestamp : Number.NEGATIVE_INFINITY,
    )
    if (updatedTimestamp <= newestTimestamp) return false

    const next = { ...taxiLocationsRef.current, [key]: { ...position, updatedUtc } }
    taxiLocationsRef.current = next
    setTaxiLocations(next)
    return true
  }

  function replaceTrips(nextTrips) {
    tripsRef.current = nextTrips
    for (const item of nextTrips) {
      if (!['Accepted', 'InProgress'].includes(item.status)) continue
      recordTaxiLocation(
        item.id,
        item.driverLatitude,
        item.driverLongitude,
        item.driverLocationUpdatedUtc,
        false,
      )
    }
    setTrips(nextTrips)
  }

  const passengerActiveTripIds = user?.role === 'Passenger'
    ? trips
      .filter((item) => ['Pending', 'Accepted', 'InProgress'].includes(item.status))
      .map((item) => item.id)
    : []
  const passengerTripKey = passengerActiveTripIds.join(',')
  const passengerActiveTripIdsRef = useRef(passengerActiveTripIds)
  passengerActiveTripIdsRef.current = passengerActiveTripIds

  // Descarta ubicaciones en cuanto el viaje deja de estar activo.
  useEffect(() => {
    const activeIds = new Set(passengerActiveTripIds.map(String))
    const next = Object.fromEntries(
      Object.entries(taxiLocationsRef.current).filter(([tripId]) => activeIds.has(tripId)),
    )
    if (Object.keys(next).length !== Object.keys(taxiLocationsRef.current).length) {
      taxiLocationsRef.current = next
      setTaxiLocations(next)
    }
  }, [passengerTripKey])

  // La lista de viajes llega ordenada por fecha; el pasajero tiene como máximo un viaje activo.
  const activePassengerTrip = user?.role === 'Passenger'
    ? trips.find((item) => ['Pending', 'Accepted', 'InProgress'].includes(item.status)) || null
    : null
  const activeTaxiLocation = activePassengerTrip
    ? taxiLocations[activePassengerTrip.id] || (
      activePassengerTrip.driverLatitude != null && activePassengerTrip.driverLongitude != null
        ? { latitude: activePassengerTrip.driverLatitude, longitude: activePassengerTrip.driverLongitude }
        : null
    )
    : null

  // Al montar con un usuario guardado en sessionStorage se valida la sesión
  // real contra la API. Solo un 401/403 cierra la sesión local; un fallo de
  // red temporal conserva el perfil para no expulsar al usuario sin motivo.
  useEffect(() => {
    if (sessionCheckedRef.current) return
    sessionCheckedRef.current = true

    if (!getStoredUser()) return

    api.me()
      .then((fresh) => {
        if (!fresh) return
        saveSession({ user: fresh })
        setUser(fresh)
      })
      .catch((reason) => {
        if (reason?.status === 401 || reason?.status === 403) {
          clearSession()
          setUser(null)
          tripsRef.current = []
          setTrips([])
          setTaxiLocations({})
          taxiLocationsRef.current = {}
          setTripsLoaded(false)
          setSection('home')
          setNotice('Tu sesión expiró. Inicia sesión de nuevo.')
        } else {
          setError(reason?.message || 'No se pudo verificar la sesión con el servidor.')
        }
      })
  }, [])

  useEffect(() => {
    if (user?.role !== 'Passenger') return
    if (skipTripsLoadRef.current) {
      skipTripsLoadRef.current = false
      return
    }
    execute(loadTrips)
  }, [user])

  async function execute(action) {
    try {
      setError('')
      setNotice('')
      setLoading(true)
      await action()
    } catch (reason) {
      setError(reason.message)
    } finally {
      setLoading(false)
    }
  }

  async function loadTrips() {
    try {
      replaceTrips(await api.trips())
    } finally {
      setTripsLoaded(true)
    }
  }

  // Actualización silenciosa para eventos SignalR y polling de respaldo.
  async function refreshTripsQuietly() {
    try {
      replaceTrips(await api.trips())
      setTripsLoaded(true)
    } catch (reason) {
      console.warn('No se pudieron actualizar los viajes en segundo plano.', reason)
    }
  }

  // Conexión SignalR del pasajero: escucha cambios de sus viajes activos y
  // mensajes del chat de viaje.
  useEffect(() => {
    if (user?.role !== 'Passenger' || !hasSession()) {
      setPassengerHubState('disconnected')
      return undefined
    }

    const connection = createTaxiHubConnection()
    passengerConnectionRef.current = connection
    let disposed = false

    function reloadTrips() {
      if (disposed) return
      refreshTripsQuietly()
    }

    function handleMessage(message) {
      if (disposed) return
      setLatestMessage(message)
    }

    function handleTaxiLocation(location) {
      if (disposed || !location?.tripId) return
      if (!passengerActiveTripIdsRef.current.some((tripId) => String(tripId) === String(location.tripId))) return
      recordTaxiLocation(location.tripId, location.latitude, location.longitude, location.updatedUtc)
    }

    function rejoinTrips() {
      if (disposed) return
      passengerJoinedRef.current.clear()
      syncTripGroups(connection, passengerJoinedRef, passengerActiveTripIdsRef.current)
    }

    connection.on('TripUpdated', reloadTrips)
    connection.on('Message', handleMessage)
    connection.on('TripDriverLocationUpdated', handleTaxiLocation)

    connection.onreconnecting((error) => {
      console.warn('SignalR reconectando…', error)
      if (!disposed) setPassengerHubState('reconnecting')
    })
    connection.onreconnected(() => {
      if (disposed) return
      setPassengerHubState('connected')
      rejoinTrips()
    })
    connection.onclose((error) => {
      if (error) console.warn('SignalR cerrado con error.', error)
      passengerJoinedRef.current.clear()
      if (!disposed) setPassengerHubState('disconnected')
    })

    connection.start()
      .then(() => {
        if (disposed) return
        setPassengerHubState('connected')
        rejoinTrips()
      })
      .catch((error) => {
        console.warn('No se pudo conectar al hub de tiempo real.', error)
        if (!disposed) setPassengerHubState('disconnected')
      })

    return () => {
      disposed = true
      connection.off('TripUpdated', reloadTrips)
      connection.off('Message', handleMessage)
      connection.off('TripDriverLocationUpdated', handleTaxiLocation)
      passengerJoinedRef.current.clear()
      passengerConnectionRef.current = null
      connection.stop().catch(() => undefined)
    }
  }, [user?.role, user?.id])

  useEffect(() => {
    syncTripGroups(passengerConnectionRef.current, passengerJoinedRef, passengerActiveTripIds)
  }, [passengerTripKey, passengerHubState, user?.role])

  // Polling de respaldo mientras el hosting no garantice WebSockets estables.
  useEffect(() => {
    if (user?.role !== 'Passenger') return undefined
    const interval = window.setInterval(() => {
      if (document.visibilityState === 'visible') refreshTripsQuietly()
    }, 20000)
    return () => window.clearInterval(interval)
  }, [user?.role, user?.id])

  async function requestEmergencyLocation() {
    if (!navigator.geolocation) {
      throw new Error('Este navegador no permite obtener la ubicación.')
    }

    return new Promise((resolve, reject) => {
      navigator.geolocation.getCurrentPosition(
        (position) => resolve({ latitude: position.coords.latitude, longitude: position.coords.longitude }),
        () => reject(new Error('Se necesita permitir la ubicación para enviar la emergencia.')),
        { enableHighAccuracy: true, timeout: 10000 },
      )
    })
  }

  async function sendPassengerEmergency() {
    const location = await requestEmergencyLocation()
    await api.passengerEmergency({ ...emergency, ...location })
    setEmergency(emptyEmergency)
    setNotice('La emergencia fue enviada a la central por WhatsApp.')
  }

  async function handlePassengerEmergency(event) {
    event.preventDefault()
    await execute(sendPassengerEmergency)
  }

  async function handleLogin(event) {
    event.preventDefault()
    await execute(async () => {
      const response = await api.login(login.email, login.password)
      saveSession(response)
      setUser(response.user)
      setSection('home')
      setAuthOpen(false)
      setPublicSection('home')
      setNotice('Sesión iniciada correctamente.')
    })
  }

  async function handleRequestOtp(event) {
    event.preventDefault()
    await execute(async () => {
      const response = await api.requestOtp(otp.phone)
      setOtp((current) => ({ ...current, devCode: response?.devCode || '' }))
      // El código de desarrollo se muestra solo en `.otp-dev-code`.
      setNotice('Código enviado por WhatsApp.')
    })
  }

  async function handleVerifyOtp(event) {
    event.preventDefault()
    const pendingSection = publicSection

    await execute(async () => {
      const response = await api.verifyOtp(otp.phone, otp.code)
      saveSession(response)
      // El inicio de sesión recién verificado hace su propia carga de viajes
      // para no competir con el efecto inicial del panel.
      skipTripsLoadRef.current = true
      setUser(response.user)
      setSection('home')
      setAuthOpen(false)
      setPublicSection('home')

      let pendingError = null
      try {
        if (pendingSection === 'trips') {
          await api.createTrip(trip)
          setTrip(emptyTrip)
          setNotice('Viaje creado correctamente.')
        } else if (pendingSection === 'emergency') {
          await sendPassengerEmergency()
        } else {
          setNotice('Sesión de pasajero iniciada.')
        }
      } catch (reason) {
        pendingError = reason
      }

      try {
        await loadTrips()
      } catch (reason) {
        pendingError = pendingError || reason
      }

      if (pendingError) throw pendingError
    })
  }

  async function handleCreateTrip(event) {
    event.preventDefault()
    await execute(async () => {
      await api.createTrip(trip)
      setTrip(emptyTrip)
      await loadTrips()
      setNotice('Viaje creado correctamente.')
    })
  }

  async function logout() {
    try { await api.logout() } catch { /* igual cerramos la sesión local */ }
    clearSession()
    setUser(null)
    tripsRef.current = []
    setTrips([])
    taxiLocationsRef.current = {}
    setTaxiLocations({})
    setTripsLoaded(false)
    setTripToCancel(null)
    setChatTrip(null)
    setSection('home')
    setError('')
    setNotice('Sesión cerrada.')
  }

  function requestCancelTrip(trip) {
    setCancelReason('')
    setTripToCancel(trip)
  }

  async function confirmCancelTrip() {
    const target = tripToCancel
    if (!target) return
    const reason = cancelReason.trim() || 'Cancelado por el pasajero'
    setTripToCancel(null)
    setCancelReason('')

    await execute(async () => {
      await api.cancelTrip(target.id, reason)
      await loadTrips()
      setNotice('Viaje cancelado correctamente.')
    })
  }

  function closeAuth() {
    setAuthOpen(false)
    setError('')
    setNotice('')
  }

  function openStaffLogin() {
    setError('')
    setNotice('')
    setAuthKind('staff')
    setAuthOpen(true)
  }

  function openPassengerLogin(nextSection = 'trips') {
    setError('')
    setNotice('')
    setPublicSection(nextSection)
    setAuthKind('passenger')
    setAuthOpen(true)
  }

  function selectAuthKind(kind) {
    setError('')
    setNotice('')
    setAuthKind(kind)
  }

  if (!user) {
    return (
      <main className="page landing-page">
        <header className="topbar public-topbar">
          <Brand title="Tu viaje, más sencillo" />
          <button type="button" className="outline" onClick={openStaffLogin}>Iniciar sesión</button>
        </header>

        <nav className="main-nav" aria-label="Menú del pasajero">
          <button
            type="button"
            className={publicSection === 'home' ? 'nav-item active' : 'nav-item'}
            aria-current={publicSection === 'home' ? 'page' : undefined}
            onClick={() => setPublicSection('home')}
          >
            Inicio
          </button>
          <button
            type="button"
            className={publicSection === 'trips' ? 'nav-item active' : 'nav-item'}
            aria-current={publicSection === 'trips' ? 'page' : undefined}
            onClick={() => setPublicSection('trips')}
          >
            Solicitar viaje
          </button>
        </nav>

        {!authOpen && <Feedback error={error} notice={notice} />}

        {publicSection === 'home' && (
          <section className="card passenger-hero">
            <p className="eyebrow">Servicio de taxi</p>
            <h2>¿A dónde necesitas ir?</h2>
            <p className="muted">Solicita un taxi o contacta a la central desde esta misma pantalla.</p>
            <div className="button-row">
              <button type="button" className="primary" onClick={() => setPublicSection('trips')}>Solicitar viaje</button>
              <button type="button" className="danger" onClick={() => setPublicSection('emergency')}>Tengo una emergencia</button>
            </div>
          </section>
        )}

        {publicSection === 'trips' && (
          <section className="card public-form-card">
            <p className="eyebrow">Solicitud de viaje</p>
            <h2>Solicitar taxi</h2>
            <p className="muted">Completa la solicitud. Se te pedirá verificar tu teléfono antes de enviarla.</p>
            <TripRequestForm
              trip={trip}
              onChange={setTrip}
              onSubmit={(event) => {
                event.preventDefault()
                openPassengerLogin('trips')
              }}
              submitLabel="Continuar para solicitar"
              disabled={loading}
            />
          </section>
        )}

        {publicSection === 'emergency' && (
          <section className="card passenger-emergency public-form-card">
            <p className="eyebrow">Atención de la central</p>
            <h2>Emergencia</h2>
            <p className="muted">Describe lo que ocurre. Primero verificaremos tu teléfono y después enviaremos la ubicación a la central.</p>
            <form
              onSubmit={(event) => {
                event.preventDefault()
                openPassengerLogin('emergency')
              }}
              className="form-stack"
            >
              <label>
                ¿Qué está pasando?
                <textarea
                  required
                  maxLength="1000"
                  value={emergency.description}
                  onChange={(event) => setEmergency({ ...emergency, description: event.target.value })}
                  placeholder="Describe la situación..."
                />
              </label>
              <button type="submit" className="danger" disabled={loading}>Continuar con emergencia</button>
            </form>
          </section>
        )}

        {authOpen && (
          <Modal labelledBy="login-title" onClose={closeAuth}>
            <div className="modal-header">
              <div>
                <p className="eyebrow">{authKind === 'passenger' ? 'Verificación de pasajero' : 'Acceso de personal'}</p>
                <h2 id="login-title">{authKind === 'passenger' ? 'Verifica tu teléfono' : 'Iniciar sesión'}</h2>
              </div>
              <button type="button" className="modal-close" aria-label="Cerrar" onClick={closeAuth}>×</button>
            </div>

            <div className="tabs" role="tablist" aria-label="Tipo de acceso">
              <button
                type="button"
                role="tab"
                id="auth-tab-staff"
                aria-controls="auth-panel"
                aria-selected={authKind === 'staff'}
                className={authKind === 'staff' ? 'tab active' : 'tab'}
                onClick={() => selectAuthKind('staff')}
              >
                Chofer / administrador
              </button>
              <button
                type="button"
                role="tab"
                id="auth-tab-passenger"
                aria-controls="auth-panel"
                aria-selected={authKind === 'passenger'}
                className={authKind === 'passenger' ? 'tab active' : 'tab'}
                onClick={() => selectAuthKind('passenger')}
              >
                Pasajero
              </button>
            </div>

            <div id="auth-panel" role="tabpanel" aria-labelledby={authKind === 'staff' ? 'auth-tab-staff' : 'auth-tab-passenger'}>
            {authKind === 'staff' ? (
              <form onSubmit={handleLogin} className="form-stack">
                <label>
                  Correo electrónico
                  <input
                    type="email"
                    autoComplete="email"
                    data-autofocus
                    required
                    value={login.email}
                    onChange={(event) => setLogin({ ...login, email: event.target.value })}
                  />
                </label>
                <label>
                  Contraseña
                  <input
                    type="password"
                    autoComplete="current-password"
                    required
                    value={login.password}
                    onChange={(event) => setLogin({ ...login, password: event.target.value })}
                  />
                </label>
                <button type="submit" className="primary" disabled={loading}>{loading ? 'Entrando…' : 'Entrar'}</button>
              </form>
            ) : (
              <div className="form-stack">
                <form onSubmit={handleRequestOtp} className="form-stack">
                  <label>
                    Teléfono
                    <input
                      type="tel"
                      inputMode="tel"
                      autoComplete="tel"
                      data-autofocus
                      required
                      value={otp.phone}
                      placeholder="50688889999"
                      aria-describedby="otp-phone-help"
                      onChange={(event) => setOtp({ ...otp, phone: event.target.value })}
                    />
                    <small id="otp-phone-help" className="help-text">Incluye el código de país, por ejemplo 50688889999.</small>
                  </label>
                  <button type="submit" className="secondary" disabled={loading}>Solicitar código</button>
                </form>

                {otp.devCode && (
                  <p className="otp-dev-code" role="status">Código de desarrollo: <strong>{otp.devCode}</strong></p>
                )}

                <form onSubmit={handleVerifyOtp} className="form-stack">
                  <label>
                    Código OTP
                    <input
                      inputMode="numeric"
                      autoComplete="one-time-code"
                      pattern="[0-9]*"
                      maxLength="6"
                      required
                      value={otp.code}
                      aria-describedby="otp-code-help"
                      onChange={(event) => setOtp({ ...otp, code: event.target.value })}
                    />
                    <small id="otp-code-help" className="help-text">Ingresa el código de 6 dígitos que recibiste.</small>
                  </label>
                  <button type="submit" className="primary" disabled={loading}>Verificar y entrar</button>
                </form>
              </div>
            )}
            </div>

            <Feedback error={error} notice={notice} />
          </Modal>
        )}
        <Footer />
      </main>
    )
  }

  if (user.role === 'Admin') {
    return (
      <main className="page">
        <PanelHeader user={user} onLogout={logout} title="Panel administrativo" section={section} onSectionChange={setSection} />
        <Feedback error={error} notice={notice} />
        <AdminPanel execute={execute} section={section} loading={loading} />
        <Footer />
      </main>
    )
  }

  if (user.role === 'Driver') {
    return (
      <main className="page">
        <PanelHeader user={user} onLogout={logout} title="Panel del chofer" section={section} onSectionChange={setSection} />
        <Feedback error={error} notice={notice} />
        <DriverPanel user={user} execute={execute} section={section} loading={loading} />
        <Footer />
      </main>
    )
  }

  return (
    <main className="page">
      <PanelHeader user={user} onLogout={logout} title="Panel de pasajero" section={section} onSectionChange={setSection} />

      <div className="panel-realtime">
        <ConnectionStatus state={passengerHubState} />
      </div>

      <Feedback error={error} notice={notice} />

      {user.role === 'Passenger' && section === 'home' && (
        <div className="layout layout--dashboard">
          {activePassengerTrip ? (
            <ActiveTripCard
              trip={activePassengerTrip}
              taxiLocation={activeTaxiLocation}
              currentUserId={user.id}
              latestMessage={latestMessage}
              loading={loading}
              onCancel={requestCancelTrip}
            />
          ) : (
            <section className="card">
              <h2>Solicitar viaje</h2>
              <TripRequestForm
                trip={trip}
                onChange={setTrip}
                onSubmit={handleCreateTrip}
                submitLabel="Solicitar taxi"
                disabled={loading}
              />
            </section>
          )}

          <section className="card passenger-emergency">
            <p className="eyebrow">Atención de la central</p>
            <h2>Emergencia</h2>
            <p className="muted">Describe lo que ocurre. Enviaremos tu mensaje y ubicación por WhatsApp a la central.</p>
            <form onSubmit={handlePassengerEmergency} className="form-stack">
              <label>
                ¿Qué está pasando?
                <textarea
                  required
                  maxLength="1000"
                  value={emergency.description}
                  onChange={(event) => setEmergency({ ...emergency, description: event.target.value })}
                  placeholder="Describe la situación..."
                />
              </label>
              <button type="submit" className="danger" disabled={loading}>Enviar emergencia</button>
            </form>
          </section>

          <section className="card trips-card">
            <div className="section-heading">
              <div>
                <h2>Historial de viajes</h2>
                <p className="muted">Consulta tus viajes y el chofer asignado.</p>
              </div>
              <button type="button" className="outline" onClick={() => execute(loadTrips)} disabled={loading}>Actualizar</button>
            </div>
            <TripList
              trips={trips}
              loaded={tripsLoaded}
              loading={loading}
              onCancel={requestCancelTrip}
              onChat={setChatTrip}
            />
          </section>
        </div>
      )}

      {user.role === 'Passenger' && section === 'trips' && (
        <section className="card trips-card">
          <div className="section-heading">
            <div>
              <h2>Mis viajes</h2>
              <p className="muted">Estado actualizado desde el servicio de viajes.</p>
            </div>
            <button type="button" className="outline" onClick={() => execute(loadTrips)} disabled={loading}>Actualizar</button>
          </div>
          <TripList
            trips={trips}
            loaded={tripsLoaded}
            loading={loading}
            onCancel={requestCancelTrip}
            onChat={setChatTrip}
          />
        </section>
      )}

      {user.role === 'Passenger' && section === 'profile' && (
        <section className="card">
          <p className="eyebrow">Cuenta</p>
          <h2>Mi perfil</h2>
          <p className="muted">Sesión activa para {user.fullName || user.phone || user.email}.</p>
        </section>
      )}

      {tripToCancel && (
        <Modal
          labelledBy="cancel-trip-title"
          describedBy="cancel-trip-desc"
          className="alert-modal"
          onClose={() => setTripToCancel(null)}
        >
          <div className="modal-header">
            <div>
              <p className="eyebrow">Cancelar viaje</p>
              <h2 id="cancel-trip-title">¿Cancelar tu viaje?</h2>
            </div>
            <button type="button" className="modal-close" aria-label="Cerrar" onClick={() => setTripToCancel(null)}>×</button>
          </div>
          <p id="cancel-trip-desc" className="muted">
            Se cancelará el viaje a <strong>{tripToCancel.zone}</strong> ({tripToCancel.exactAddress}).
            {tripToCancel.status === 'Accepted' ? ' El chofer asignado será notificado.' : ''}
          </p>
          <form
            className="form-stack"
            onSubmit={(event) => {
              event.preventDefault()
              confirmCancelTrip()
            }}
          >
            <label>
              Motivo (opcional)
              <input
                type="text"
                maxLength="200"
                value={cancelReason}
                placeholder="Ej.: cambié de planes"
                onChange={(event) => setCancelReason(event.target.value)}
              />
            </label>
            <div className="button-row">
              <button
                type="button"
                className="outline"
                data-autofocus
                disabled={loading}
                onClick={() => setTripToCancel(null)}
              >
                No, conservar
              </button>
              <button type="submit" className="danger" disabled={loading}>
                {loading ? 'Cancelando…' : 'Sí, cancelar viaje'}
              </button>
            </div>
          </form>
        </Modal>
      )}

      {chatTrip && (
        <TripChatModal
          trip={chatTrip}
          currentUserId={user.id}
          latestMessage={latestMessage}
          onClose={() => setChatTrip(null)}
        />
      )}

      <Footer />
    </main>
  )
}

function Footer() {
  return (
    <footer className="site-footer">
      <span>Un Taxi Rojo · Puntarenas</span>
      <span>Creador: <a href="https://github.com/JFabiohm" target="_blank" rel="noreferrer">JFabiohm</a></span>
      <a href="tel:+50672751834">+506 7275-1834</a>
    </footer>
  )
}

function PanelHeader({ user, onLogout, title, section, onSectionChange }) {
  return (
    <>
      <header className="topbar">
        <Brand title={title} />
        <div className="user-actions">
          <span className="user-name">{user.fullName || user.email || user.phone}</span>
          <button type="button" className="outline" onClick={onLogout}>Cerrar sesión</button>
        </div>
      </header>
      <Navigation role={user.role} section={section} onSectionChange={onSectionChange} />
    </>
  )
}

function Navigation({ role, section, onSectionChange }) {
  const items = role === 'Admin'
    ? [['home', 'Inicio'], ['requests', 'Peticiones'], ['passengers', 'Pasajeros'], ['drivers', 'Choferes'], ['map', 'Mapa'], ['emergencies', 'Emergencias'], ['profile', 'Perfil']]
    : role === 'Driver'
      ? [['home', 'Inicio'], ['requests', 'Peticiones'], ['services', 'Servicios'], ['history', 'Ganancias'], ['profile', 'Perfil']]
      : [['home', 'Inicio'], ['trips', 'Viajes'], ['profile', 'Perfil']]

  return (
    <nav className="main-nav" aria-label="Navegación principal">
      {items.map(([value, label]) => (
        <button
          key={value}
          type="button"
          className={section === value ? 'nav-item active' : 'nav-item'}
          aria-current={section === value ? 'page' : undefined}
          onClick={() => onSectionChange(value)}
        >
          {label}
        </button>
      ))}
    </nav>
  )
}

export default App
