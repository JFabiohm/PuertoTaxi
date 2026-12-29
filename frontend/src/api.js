const API_URL = (import.meta.env.VITE_API_URL || 'http://localhost:5218').replace(/\/$/, '')
const USER_KEY = 'puertotaxi.user'

// El access/refresh token vive en cookies HttpOnly del servidor. Aquí solo se
// guarda el perfil (sin secretos) para saber si hay sesión y mostrar el nombre.
export function saveSession(response) {
  sessionStorage.setItem(USER_KEY, JSON.stringify(response.user))
}

export function getStoredUser() {
  const value = sessionStorage.getItem(USER_KEY)
  if (!value) return null
  try {
    return JSON.parse(value)
  } catch {
    // Storage corrupto: se descarta para no romper el render.
    sessionStorage.removeItem(USER_KEY)
    return null
  }
}

export function hasSession() {
  return getStoredUser() !== null
}

export function clearSession() {
  sessionStorage.removeItem(USER_KEY)
}

// Single-flight: si varias peticiones reciben 401 a la vez, todas comparten
// una sola llamada a /api/auth/refresh y reintentan si tuvo éxito.
let refreshPromise = null

function refreshSession() {
  if (refreshPromise) return refreshPromise

  refreshPromise = (async () => {
    try {
      const res = await fetch(`${API_URL}/api/auth/refresh`, {
        method: 'POST',
        headers: { 'X-Cookie-Auth': '1' },
        credentials: 'include',
      })
      // Solo se limpia la sesión cuando el servidor confirma que ya no es
      // válida; un error 5xx o de red no debe cerrar sesión por sí solo.
      if (res.status === 401 || res.status === 403) clearSession()
      return res.ok
    } catch {
      // Error de red temporal: se conserva la sesión local para reintentar.
      return false
    } finally {
      refreshPromise = null
    }
  })()

  return refreshPromise
}

function createApiError(message, status, payload, isNetwork = false) {
  const error = new Error(message)
  error.status = status
  error.isNetwork = isNetwork
  if (payload && typeof payload === 'object') {
    error.title = payload.title || null
    error.detail = payload.detail || null
  }
  return error
}

async function request(path, options = {}, canRetry = true) {
  const headers = new Headers(options.headers)
  headers.set('X-Cookie-Auth', '1') // la API omite los tokens en la respuesta

  if (options.body !== undefined) {
    headers.set('Content-Type', 'application/json')
  }

  let response
  try {
    response = await fetch(`${API_URL}${path}`, {
      ...options,
      headers,
      credentials: 'include',
    })
  } catch {
    throw createApiError(
      'No se pudo conectar con el servidor. Revisa tu conexión e intenta de nuevo.',
      0,
      null,
      true,
    )
  }

  if (response.status === 401 && canRetry && !path.startsWith('/api/auth/')) {
    const refreshed = await refreshSession()
    if (refreshed) return request(path, options, false)
  }

  if (response.status === 204) return null

  const contentType = response.headers.get('content-type') || ''
  const payload = contentType.includes('json')
    ? await response.json().catch(() => null)
    : await response.text()

  if (!response.ok) {
    throw createApiError(errorMessage(payload, response.status), response.status, payload)
  }

  return payload
}

// Normaliza errores de la API: mensajes de validación, ProblemDetails o texto
// plano. Evita mostrar HTML completo o "[object Object]" al usuario.
function errorMessage(payload, status) {
  if (typeof payload === 'string') {
    const text = payload.trim()
    if (text && !/^<!doctype|^<html/i.test(text)) {
      return text.length > 200 ? `${text.slice(0, 200)}…` : text
    }
    return `Error HTTP ${status}`
  }

  if (payload && typeof payload === 'object') {
    const validationMessage = payload.errors && typeof payload.errors === 'object'
      ? Object.values(payload.errors).flat().find(Boolean)
      : null
    const message = validationMessage || payload.detail || payload.title || payload.message || payload.error
    if (typeof message === 'string' && message.trim()) return message
  }

  return `Error HTTP ${status}`
}

const json = (body) => JSON.stringify(body)

export const api = {
  login: (email, password) => request('/api/auth/login', {
    method: 'POST',
    body: json({ email, password }),
  }),
  requestOtp: (phone) => request('/api/auth/otp/request', {
    method: 'POST',
    body: json({ phone }),
  }),
  verifyOtp: (phone, code) => request('/api/auth/otp/verify', {
    method: 'POST',
    body: json({ phone, code }),
  }),
  me: () => request('/api/me'),
  trips: (take = 50) => request(`/api/trips/me?take=${take}`),
  earnings: () => request('/api/trips/me/summary'),
  availableTrips: () => request('/api/trips/available'),
  createTrip: (trip) => request('/api/trips', {
    method: 'POST',
    body: json(trip),
  }),
  passengerEmergency: (emergency) => request('/api/emergency/passenger', {
    method: 'POST',
    body: json(emergency),
  }),
  acceptTrip: (id) => request(`/api/trips/${id}/accept`, { method: 'POST' }),
  startTrip: (id) => request(`/api/trips/${id}/start`, { method: 'POST' }),
  completeTrip: (id, price) => request(`/api/trips/${id}/complete`, {
    method: 'POST',
    body: json({ price }),
  }),
  cancelTrip: (id, reason) => request(`/api/trips/${id}/cancel`, {
    method: 'POST',
    body: json({ reason }),
  }),
  tripMessages: (id) => request(`/api/trips/${id}/messages`),
  sendTripMessage: (id, text) => request(`/api/trips/${id}/messages`, {
    method: 'POST',
    body: json({ text, audioData: null }),
  }),
  drivers: () => request('/api/drivers'),
  updateDriverStatus: (status) => request('/api/drivers/me/status', {
    method: 'PATCH',
    body: json({ status }),
  }),
  updateDriverLocation: (latitude, longitude) => request('/api/drivers/me/location', {
    method: 'PATCH',
    body: json({ latitude, longitude }),
  }),
  updateDriverPreferences: (preferences) => request('/api/drivers/me/preferences', {
    method: 'PATCH',
    body: json(preferences),
  }),
  triggerEmergency: (emergency) => request('/api/emergency', {
    method: 'POST',
    body: json(emergency),
  }),
  activeEmergencies: () => request('/api/emergency/active'),
  passengerEmergencies: () => request('/api/emergency/passenger'),
  resolveEmergency: (id, note) => request(`/api/emergency/${id}/resolve`, {
    method: 'POST',
    body: json({ note }),
  }),
  adminDrivers: () => request('/api/admin/drivers'),
  adminUsers: () => request('/api/admin/users'),
  adminPassengers: () => request('/api/admin/passengers'),
  createDriver: (driver) => request('/api/admin/drivers', {
    method: 'POST',
    body: json(driver),
  }),
  updateAdminDriver: (id, driver) => request(`/api/admin/drivers/${id}`, {
    method: 'PUT',
    body: json(driver),
  }),
  deactivateDriver: (id) => request(`/api/admin/drivers/${id}`, { method: 'DELETE' }),
  setDriverActive: (id, isActive) => request(`/api/admin/drivers/${id}`, {
    method: 'PUT',
    body: json({ isActive }),
  }),
  adminStats: () => request('/api/admin/stats'),
  audit: () => request('/api/admin/audit?take=100'),
  logout: () => request('/api/auth/logout', { method: 'POST' }),
}

export { API_URL }
