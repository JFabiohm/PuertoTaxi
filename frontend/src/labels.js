// Etiquetas en español para los valores crudos que devuelve la API.
// Los valores crudos se conservan intactos para filtros, envíos y clases CSS
// (por ejemplo `status-${valor.toLowerCase()}`); aquí solo se traducen.

export const ZONES = [
  'Barrio El Carmen',
  'Puntarenas Centro',
  'El Cocal',
  'La Gran Chacarita',
  'El Boli',
  'Ant. Hospital y alrededores',
  'Caldera',
  'El Roble-Jireth',
  'Alrededores de Plamas-JuanitoMora',
  'Doña Cecilia-Almedros-Santa Rosa',
  'Feria-BarrrancaCentro-Cruce',
  'Costanera-Reseda-Chaguite',
]

// `SEDAN` es el valor canónico que usa la API para perfiles de chofer y que
// también se guarda en viajes nuevos. `SEDÁN` se mantiene como alias de
// lectura para viajes históricos.
export const UNIT_TYPE_OPTIONS = [
  { value: 'CUALQUIERA', label: 'Cualquiera' },
  { value: 'SEDAN', label: 'Sedán' },
  { value: 'RURAL', label: 'Rural' },
  { value: 'DISCAPACIDAD', label: 'Discapacidad' },
  { value: 'VAN', label: 'Van (6 pasajeros)' },
]

export const DRIVER_UNIT_TYPE_OPTIONS = UNIT_TYPE_OPTIONS.filter(
  (option) => option.value !== 'CUALQUIERA',
)

export const PAYMENT_OPTIONS = [
  { value: 'Sinpe', label: 'SINPE' },
  { value: 'Cash', label: 'Efectivo' },
]

const PAYMENT_LABEL = Object.fromEntries(
  PAYMENT_OPTIONS.map(({ value, label }) => [value, label]),
)

const UNIT_TYPE_LABEL = {
  CUALQUIERA: 'Cualquiera',
  SEDAN: 'Sedán',
  SEDÁN: 'Sedán',
  RURAL: 'Rural',
  DISCAPACIDAD: 'Discapacidad',
  VAN: 'Van (6 pasajeros)',
}

const TRIP_STATUS_LABEL = {
  Pending: 'Pendiente',
  Accepted: 'Aceptado',
  InProgress: 'En curso',
  Completed: 'Completado',
  Cancelled: 'Cancelado',
}

const DRIVER_STATUS_LABEL = {
  Offline: 'Desconectado',
  Available: 'Disponible',
  OnTrip: 'En viaje',
}

const ROLE_LABEL = {
  Passenger: 'Pasajero',
  Driver: 'Chofer',
  Admin: 'Administrador',
}

const SENDER_ROLE_LABEL = {
  Passenger: 'Pasajero',
  Driver: 'Chofer',
}

const EMERGENCY_DELIVERY_STATUS_LABEL = {
  Pending: 'Pendiente',
  Sent: 'Enviada',
  Failed: 'Falló',
}

export function tripStatusLabel(value) {
  return TRIP_STATUS_LABEL[value] || value || 'Sin estado'
}

export function driverStatusLabel(value) {
  return DRIVER_STATUS_LABEL[value] || value || 'Sin estado'
}

export function paymentLabel(value) {
  return PAYMENT_LABEL[value] || value || '—'
}

export function unitTypeLabel(value) {
  return UNIT_TYPE_LABEL[value] || value || '—'
}

export function roleLabel(value) {
  return ROLE_LABEL[value] || value || '—'
}

export function senderRoleLabel(value) {
  return SENDER_ROLE_LABEL[value] || value || 'Participante'
}

export function emergencyDeliveryStatusLabel(value) {
  return EMERGENCY_DELIVERY_STATUS_LABEL[value] || value || 'Pendiente'
}

export function emergencyDeliveryStatusClass(value) {
  if (value === 'Sent') return 'status-completed'
  if (value === 'Failed') return 'status-cancelled'
  return 'status-pending'
}

export function tripStatusClass(value) {
  return `status-${String(value || 'unknown').toLowerCase()}`
}

export function driverStatusClass(value) {
  return `status-${String(value || 'unknown').toLowerCase()}`
}
