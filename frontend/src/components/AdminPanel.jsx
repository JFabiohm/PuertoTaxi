import { useEffect, useRef, useState } from 'react'
import { api, hasSession } from '../api'
import { createTaxiHubConnection } from '../realtime'
import { normalizeCoordinates } from '../location'
import {
  DRIVER_UNIT_TYPE_OPTIONS,
  ZONES,
  driverStatusClass,
  driverStatusLabel,
  emergencyDeliveryStatusClass,
  emergencyDeliveryStatusLabel,
  paymentLabel,
  tripStatusClass,
  tripStatusLabel,
  unitTypeLabel,
} from '../labels'
import ConnectionStatus from './ConnectionStatus'
import DataTable from './DataTable'
import MapView from './MapView'
import Modal from './Modal'

// Refresco de la lista de choferes mientras el mapa está abierto: los choferes
// que se desconectan dejan de aparecer sin recargar la página.
const MAP_REFRESH_MS = 20000

const emptyDriver = {
  fullName: '',
  phone: '',
  email: '',
  password: '',
  licensePlate: '',
  unitType: 'SEDAN',
  currentZone: 'Puntarenas Centro',
}

export default function AdminPanel({ execute, section, loading }) {
  const [drivers, setDrivers] = useState([])
  const [passengers, setPassengers] = useState([])
  const [trips, setTrips] = useState([])
  const [stats, setStats] = useState(null)
  const [emergencies, setEmergencies] = useState([])
  const [passengerEmergencies, setPassengerEmergencies] = useState([])
  const [loaded, setLoaded] = useState(false)
  const [driverForm, setDriverForm] = useState({ ...emptyDriver })
  const [editingId, setEditingId] = useState(null)
  const [showForm, setShowForm] = useState(false)
  const [driverToDeactivate, setDriverToDeactivate] = useState(null)
  const [liveLocations, setLiveLocations] = useState({})
  const [hubState, setHubState] = useState('disconnected')
  // Espejo de la lista de emergencias activas para calcular cambios en vivo
  // (creada/actualizada/resuelta) sin esperar al siguiente render.
  const emergenciesRef = useRef([])

  function applyEmergencies(next) {
    emergenciesRef.current = next
    setEmergencies(next)
    setStats((current) => {
      if (!current || current.activeEmergencies === next.length) return current
      return { ...current, activeEmergencies: next.length }
    })
  }

  async function load() {
    const [
      driversResult,
      passengersResult,
      tripsResult,
      statsResult,
      emergenciesResult,
      passengerEmergenciesResult,
    ] = await Promise.allSettled([
      api.adminDrivers(),
      api.adminPassengers(),
      api.trips(),
      api.adminStats(),
      api.activeEmergencies(),
      api.passengerEmergencies(),
    ])

    if (driversResult.status === 'fulfilled') setDrivers(driversResult.value || [])
    if (passengersResult.status === 'fulfilled') setPassengers(passengersResult.value || [])
    if (tripsResult.status === 'fulfilled') setTrips(tripsResult.value || [])
    if (statsResult.status === 'fulfilled') setStats(statsResult.value || null)
    if (emergenciesResult.status === 'fulfilled') {
      const list = emergenciesResult.value || []
      emergenciesRef.current = list
      setEmergencies(list)
    }
    if (passengerEmergenciesResult.status === 'fulfilled') {
      setPassengerEmergencies(passengerEmergenciesResult.value || [])
    }
    setLoaded(true)

    // Si algún endpoint falla, se conservan los datos de los demás y se
    // muestra el primer error en el aviso global.
    const failed = [
      driversResult,
      passengersResult,
      tripsResult,
      statsResult,
      emergenciesResult,
      passengerEmergenciesResult,
    ].find((result) => result.status === 'rejected')
    if (failed) throw failed.reason
  }

  useEffect(() => {
    if (section !== 'map') return undefined
    const interval = window.setInterval(() => {
      if (document.visibilityState !== 'visible') return
      api.adminDrivers().then((list) => setDrivers(list || [])).catch(() => undefined)
    }, MAP_REFRESH_MS)
    return () => window.clearInterval(interval)
  }, [section])

  useEffect(() => {
    execute(load)

    if (!hasSession()) return undefined

    const connection = createTaxiHubConnection()
    let disposed = false

    function handleDriverLocation(location) {
      if (disposed || !location?.driverId) return
      setLiveLocations((current) => ({ ...current, [location.driverId]: location }))
    }

    // Payload: EmergencyDto. Si la alerta sigue activa se agrega o actualiza
    // por id (la misma fila al reactivar); si ya no está activa se quita.
    function handleEmergencyCreated(emergency) {
      if (disposed || !emergency?.id) return
      const current = emergenciesRef.current
      const exists = current.some((item) => item.id === emergency.id)

      if (emergency.isActive === false) {
        if (exists) applyEmergencies(current.filter((item) => item.id !== emergency.id))
        return
      }

      applyEmergencies(
        exists
          ? current.map((item) => (item.id === emergency.id ? emergency : item))
          : [emergency, ...current],
      )
    }

    // Payload del notifier: { alertId }. Se acepta también string por robustez.
    function handleEmergencyResolved(payload) {
      if (disposed) return
      const alertId = typeof payload === 'string' ? payload : payload?.alertId
      if (!alertId) return
      const current = emergenciesRef.current
      if (!current.some((item) => item.id === alertId)) return
      applyEmergencies(current.filter((item) => item.id !== alertId))
    }

    connection.on('DriverLocationUpdated', handleDriverLocation)
    connection.on('EmergencyCreated', handleEmergencyCreated)
    connection.on('EmergencyResolved', handleEmergencyResolved)

    connection.onreconnecting((error) => {
      console.warn('SignalR reconectando…', error)
      if (!disposed) setHubState('reconnecting')
    })
    connection.onreconnected(() => {
      if (!disposed) setHubState('connected')
    })
    connection.onclose((error) => {
      if (error) console.warn('SignalR cerrado con error.', error)
      if (!disposed) setHubState('disconnected')
    })

    connection.start()
      .then(() => {
        if (!disposed) setHubState('connected')
      })
      .catch((error) => {
        console.warn('No se pudo conectar al hub de tiempo real.', error)
        if (!disposed) setHubState('disconnected')
      })

    return () => {
      disposed = true
      connection.off('DriverLocationUpdated', handleDriverLocation)
      connection.off('EmergencyCreated', handleEmergencyCreated)
      connection.off('EmergencyResolved', handleEmergencyResolved)
      connection.stop().catch(() => undefined)
    }
  }, [])

  async function setActive(driver, isActive) {
    await execute(async () => {
      await api.setDriverActive(driver.id, isActive)
      await load()
    })
  }

  function edit(driver) {
    setEditingId(driver.id)
    setDriverForm({
      fullName: driver.fullName || '',
      phone: driver.phone || '',
      email: driver.email || '',
      password: '',
      licensePlate: driver.licensePlate || '',
      unitType: driver.unitType || 'SEDAN',
      currentZone: driver.currentZone || 'Puntarenas Centro',
    })
    setShowForm(true)
  }

  function startCreate() {
    setEditingId(null)
    setDriverForm({ ...emptyDriver })
    setShowForm(true)
  }

  function setField(field, value) {
    setDriverForm((current) => ({ ...current, [field]: value }))
  }

  async function saveDriver(event) {
    event.preventDefault()
    await execute(async () => {
      if (editingId) {
        // `UpdateDriverRequest` no acepta placa ni contraseña: se envían solo
        // los campos editables que valida la API.
        await api.updateAdminDriver(editingId, {
          fullName: driverForm.fullName.trim(),
          phone: driverForm.phone.trim(),
          email: driverForm.email.trim(),
          unitType: driverForm.unitType,
          currentZone: driverForm.currentZone,
        })
      } else {
        await api.createDriver({
          fullName: driverForm.fullName.trim(),
          phone: driverForm.phone.trim(),
          email: driverForm.email.trim(),
          password: driverForm.password,
          licensePlate: driverForm.licensePlate.trim(),
          unitType: driverForm.unitType,
          currentZone: driverForm.currentZone,
        })
      }
      setShowForm(false)
      setEditingId(null)
      setDriverForm({ ...emptyDriver })
      await load()
    })
  }

  async function deactivate(driver) {
    await execute(async () => {
      await api.deactivateDriver(driver.id)
      setDriverToDeactivate(null)
      await load()
    })
  }

  async function resolveEmergency(id) {
    await execute(async () => {
      await api.resolveEmergency(id, 'Atendida desde la central')
      await load()
    })
  }

  const pendingTrips = trips.filter((trip) => trip.status === 'Pending')
  const activeTrips = trips.filter((trip) => ['Accepted', 'InProgress'].includes(trip.status))
  const activeDrivers = drivers.filter((driver) => driver.isActive && driver.status === 'Available')
  const taxiMarkers = activeDrivers.flatMap((driver) => {
    const position = currentPosition(driver, liveLocations[driver.id])
    return position
      ? [{ id: driver.id, kind: 'taxi', ...position, title: `${driver.fullName} · ${driver.licensePlate}` }]
      : []
  })

  const unitTypeValues = DRIVER_UNIT_TYPE_OPTIONS.map((option) => option.value)
  const unitTypeOptions = driverForm.unitType && !unitTypeValues.includes(driverForm.unitType)
    ? [{ value: driverForm.unitType, label: `${unitTypeLabel(driverForm.unitType)} (valor actual)` }, ...DRIVER_UNIT_TYPE_OPTIONS]
    : DRIVER_UNIT_TYPE_OPTIONS
  const zoneOptions = driverForm.currentZone && !ZONES.includes(driverForm.currentZone)
    ? [driverForm.currentZone, ...ZONES]
    : ZONES

  return (
    <>
      <div className="panel-realtime">
        <ConnectionStatus state={hubState} />
      </div>

      {section === 'home' && (
        stats ? (
          <section className="stats-grid" aria-label="Estadísticas">
            <Stat label="Pasajeros" value={stats.passengers} />
            <Stat label="Choferes" value={stats.drivers} />
            <Stat label="Peticiones" value={stats.pendingTrips} />
            <Stat label="Viajes activos" value={stats.activeTrips} />
            <Stat label="Emergencias" value={stats.activeEmergencies} />
            <Stat label="Emerg. pasajeros (24 h)" value={stats.passengerEmergenciesLast24h} />
          </section>
        ) : !loaded ? (
          <p className="empty" role="status">Cargando estadísticas…</p>
        ) : null
      )}

      {(section === 'home' || section === 'requests') && (
        <section className="card admin-section">
          <div className="section-heading">
            <div>
              <p className="eyebrow">Central de radio</p>
              <h2>Peticiones de viaje</h2>
            </div>
            <button type="button" className="outline" onClick={() => execute(load)} disabled={loading}>Actualizar</button>
          </div>
          <DataTable
            loading={!loaded}
            empty="No hay peticiones pendientes."
            headers={['Zona', 'Dirección', 'Pago', 'Estado']}
            rows={pendingTrips.map((trip) => [
              trip.zone,
              trip.exactAddress,
              paymentLabel(trip.paymentMethod),
              <span className={`status ${tripStatusClass(trip.status)}`}>{tripStatusLabel(trip.status)}</span>,
            ])}
          />
          {activeTrips.length > 0 && (
            <>
              <h3>Viajes activos</h3>
              <DataTable
                headers={['Zona', 'Chofer', 'Estado']}
                rows={activeTrips.map((trip) => [
                  trip.zone,
                  trip.driverName || 'Sin asignar',
                  <span className={`status ${tripStatusClass(trip.status)}`}>{tripStatusLabel(trip.status)}</span>,
                ])}
              />
            </>
          )}
        </section>
      )}

      {(section === 'home' || section === 'drivers') && (
        <section className="card admin-section">
          <div className="section-heading">
            <div>
              <h2>Choferes activos</h2>
              <p className="muted">Disponibles para recibir peticiones.</p>
            </div>
          </div>
          <DataTable
            loading={!loaded}
            empty="No hay choferes disponibles."
            headers={['Nombre', 'Placa', 'Zona', 'Estado', 'Ubicación']}
            rows={activeDrivers.map((driver) => {
              const position = currentPosition(driver, liveLocations[driver.id])
              const locationText = position
                ? `${position.latitude.toFixed(5)}, ${position.longitude.toFixed(5)}`
                : 'Sin ubicación'
              return [
                driver.fullName,
                driver.licensePlate,
                driver.currentZone,
                <span className={`status ${driverStatusClass(driver.status)}`}>{driverStatusLabel(driver.status)}</span>,
                locationText,
              ]
            })}
          />
        </section>
      )}

      {section === 'map' && (
        <section className="card admin-section">
          <div className="section-heading">
            <div>
              <p className="eyebrow">Central en vivo</p>
              <h2>Mapa de taxis activos</h2>
              <p className="muted">Solo se muestran choferes disponibles con ubicación reportada.</p>
            </div>
            <button type="button" className="outline" onClick={() => execute(load)} disabled={loading}>Actualizar</button>
          </div>
          <MapView label="Mapa de taxis activos" markers={taxiMarkers} />
          <p className="muted map-count" role="status">
            {taxiMarkers.length === 1 ? '1 taxi activo en el mapa' : `${taxiMarkers.length} taxis activos en el mapa`}
            {activeDrivers.length > taxiMarkers.length
              ? `, ${activeDrivers.length - taxiMarkers.length} sin ubicación reportada`
              : ''}
            . Se actualiza cada 20 segundos.
          </p>
        </section>
      )}

      {section === 'emergencies' && (
        <>
          <section className="card admin-section">
            <div className="section-heading">
              <div>
                <h2>Emergencias activas</h2>
              </div>
              <button type="button" className="outline" onClick={() => execute(load)} disabled={loading}>Actualizar</button>
            </div>
            <DataTable
              loading={!loaded}
              empty="No hay emergencias activas."
              headers={['Chofer', 'Placa', 'Ubicación', 'Nota', 'Acción']}
              rows={emergencies.map((emergency) => [
                emergency.driverName,
                emergency.driverPlate,
                `${emergency.latitude}, ${emergency.longitude}`,
                emergency.note?.trim() || '—',
                <button
                  type="button"
                  className="secondary small"
                  disabled={loading}
                  onClick={() => resolveEmergency(emergency.id)}
                >
                  Resolver
                </button>,
              ])}
            />
          </section>

          <section className="card admin-section">
            <div className="section-heading">
              <div>
                <p className="eyebrow">Reportes de pasajeros</p>
                <h2>Emergencias de pasajeros</h2>
                <p className="muted">Últimas emergencias recibidas y su estado de entrega por WhatsApp.</p>
              </div>
              <button type="button" className="outline" onClick={() => execute(load)} disabled={loading}>Actualizar</button>
            </div>
            <DataTable
              loading={!loaded}
              empty="No hay emergencias de pasajeros."
              headers={['Pasajero', 'Descripción', 'Ubicación', 'Estado', 'Fecha']}
              rows={passengerEmergencies.map((emergency) => [
                `${emergency.passengerName?.trim() || 'Pasajero'} · ${emergency.passengerPhone}`,
                emergency.description,
                `${emergency.latitude}, ${emergency.longitude}`,
                <span className={`status ${emergencyDeliveryStatusClass(emergency.deliveryStatus)}`}>
                  {emergencyDeliveryStatusLabel(emergency.deliveryStatus)}
                </span>,
                formatDate(emergency.createdAtUtc),
              ])}
            />
          </section>
        </>
      )}

      {section === 'profile' && (
        <section className="card admin-section">
          <p className="eyebrow">Cuenta</p>
          <h2>Mi perfil</h2>
          <p className="muted">Sesión administrativa activa.</p>
        </section>
      )}

      {section === 'passengers' && (
        <section className="card admin-section">
          <div className="section-heading">
            <div>
              <h2>Pasajeros</h2>
              <p className="muted">Consulta de solo lectura.</p>
            </div>
            <button type="button" className="outline" onClick={() => execute(load)} disabled={loading}>Actualizar</button>
          </div>
          <DataTable
            loading={!loaded}
            empty="No hay pasajeros registrados."
            headers={['Número de teléfono', 'Viajes solicitados', 'Tuvo alguna emergencia']}
            rows={passengers.map((passenger) => [
              passenger.phone,
              passenger.tripCount,
              passenger.hasEmergency
                ? <span className="status status-cancelled">Sí</span>
                : <span className="status status-available">No</span>,
            ])}
          />
        </section>
      )}

      {section === 'drivers' && (
        <section className="card admin-section">
          <div className="section-heading">
            <div>
              <h2>Gestión de choferes</h2>
              <p className="muted">Alta, actualización y desactivación lógica.</p>
            </div>
            <div className="button-row">
              <button type="button" className="outline" onClick={() => execute(load)} disabled={loading}>Actualizar</button>
              <button type="button" className="primary" onClick={startCreate} disabled={loading}>Agregar chofer</button>
            </div>
          </div>

          {showForm && (
            <form className="driver-form" onSubmit={saveDriver}>
              <h3>{editingId ? 'Editar chofer' : 'Nuevo chofer'}</h3>
              <div className="form-grid">
                <label>
                  Nombre completo
                  <input
                    required
                    autoComplete="name"
                    value={driverForm.fullName}
                    onChange={(event) => setField('fullName', event.target.value)}
                  />
                </label>
                <label>
                  Teléfono
                  <input
                    type="tel"
                    inputMode="tel"
                    autoComplete="tel"
                    required
                    value={driverForm.phone}
                    onChange={(event) => setField('phone', event.target.value)}
                  />
                </label>
                <label>
                  Correo
                  <input
                    type="email"
                    autoComplete="email"
                    required
                    value={driverForm.email}
                    onChange={(event) => setField('email', event.target.value)}
                  />
                </label>
                <label>
                  Placa
                  <input
                    required
                    readOnly={Boolean(editingId)}
                    aria-describedby={editingId ? 'plate-help' : undefined}
                    value={driverForm.licensePlate}
                    onChange={(event) => setField('licensePlate', event.target.value)}
                  />
                  {editingId && (
                    <small id="plate-help" className="help-text">La placa no se puede cambiar desde esta edición.</small>
                  )}
                </label>
                <label>
                  Tipo de unidad
                  <select
                    value={driverForm.unitType}
                    onChange={(event) => setField('unitType', event.target.value)}
                  >
                    {unitTypeOptions.map((option) => (
                      <option key={option.value} value={option.value}>{option.label}</option>
                    ))}
                  </select>
                </label>
                <label>
                  Zona
                  <select
                    value={driverForm.currentZone}
                    onChange={(event) => setField('currentZone', event.target.value)}
                  >
                    {zoneOptions.map((zone) => <option key={zone} value={zone}>{zone}</option>)}
                  </select>
                </label>
                {!editingId && (
                  <label>
                    Contraseña
                    <input
                      type="password"
                      autoComplete="new-password"
                      required
                      minLength="10"
                      value={driverForm.password}
                      onChange={(event) => setField('password', event.target.value)}
                    />
                    <small className="help-text">Mínimo 10 caracteres, con mayúscula y número.</small>
                  </label>
                )}
              </div>
              <div className="button-row">
                <button type="submit" className="primary" disabled={loading}>{loading ? 'Guardando…' : 'Guardar'}</button>
                <button type="button" className="outline" disabled={loading} onClick={() => setShowForm(false)}>Cancelar</button>
              </div>
            </form>
          )}

          <DataTable
            loading={!loaded}
            empty="No hay choferes registrados."
            headers={['Nombre', 'Contacto', 'Placa', 'Estado', 'Acciones']}
            rows={drivers.map((driver) => [
              driver.fullName,
              driver.email,
              driver.licensePlate,
              driver.isActive
                ? <span className={`status ${driverStatusClass(driver.status)}`}>{driverStatusLabel(driver.status)}</span>
                : <span className="status status-offline">Inactivo</span>,
              <div className="button-row">
                <button type="button" className="outline small" disabled={loading} onClick={() => edit(driver)}>Editar</button>
                {driver.isActive ? (
                  <button
                    type="button"
                    className="danger small"
                    disabled={loading}
                    onClick={() => setDriverToDeactivate(driver)}
                  >
                    Desactivar
                  </button>
                ) : (
                  <button
                    type="button"
                    className="secondary small"
                    disabled={loading}
                    onClick={() => setActive(driver, true)}
                  >
                    Activar
                  </button>
                )}
              </div>,
            ])}
          />
        </section>
      )}

      {driverToDeactivate && (
        <Modal labelledBy="deactivate-driver-title" onClose={() => setDriverToDeactivate(null)}>
          <div className="modal-header">
            <div>
              <p className="eyebrow">Gestión de choferes</p>
              <h2 id="deactivate-driver-title">¿Desactivar chofer?</h2>
            </div>
            <button type="button" className="modal-close" aria-label="Cerrar" onClick={() => setDriverToDeactivate(null)}>×</button>
          </div>
          <p>¿Deseas desactivar a <strong>{driverToDeactivate.fullName}</strong>?</p>
          <p className="muted">El chofer no podrá iniciar sesión ni recibir nuevas peticiones hasta que sea activado nuevamente.</p>
          <div className="button-row">
            <button type="button" className="outline" data-autofocus disabled={loading} onClick={() => setDriverToDeactivate(null)}>Cancelar</button>
            <button type="button" className="danger" disabled={loading} onClick={() => deactivate(driverToDeactivate)}>Desactivar</button>
          </div>
        </Modal>
      )}
    </>
  )
}

// Posición más reciente de un chofer: la de SignalR si llegó en esta sesión,
// si no la última guardada en la API. Nunca devuelve (0, 0) ni valores inválidos.
function currentPosition(driver, live) {
  return normalizeCoordinates(live?.latitude, live?.longitude)
    || normalizeCoordinates(driver.lastLat, driver.lastLng)
}

function formatDate(value) {
  if (!value) return '—'
  const date = new Date(value)
  if (Number.isNaN(date.getTime())) return '—'
  return date.toLocaleString('es-CR', { dateStyle: 'short', timeStyle: 'short', timeZone: 'America/Costa_Rica' })
}

function Stat({ label, value }) {
  return (
    <article className="card stat">
      <span>{label}</span>
      <strong>{value}</strong>
    </article>
  )
}
