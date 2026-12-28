import { HubConnectionBuilder, LogLevel } from '@microsoft/signalr'
import { API_URL } from './api'

// Conexión SignalR compartida por los paneles. La autenticación viaja en la
// cookie HttpOnly, nunca en la URL.
export function createTaxiHubConnection() {
  return new HubConnectionBuilder()
    .withUrl(`${API_URL}/hubs/taxi`, { withCredentials: true })
    .withAutomaticReconnect()
    .configureLogging(LogLevel.Warning)
    .build()
}

// Sincroniza las suscripciones de grupo de viaje: se une a los viajes activos
// nuevos y sale de los que dejaron de estarlo. `joinedIdsRef` es un Set<Guid>
// con los grupos ya solicitados en esta conexión.
export function syncTripGroups(connection, joinedIdsRef, nextIds) {
  if (!connection || connection.state !== 'Connected') return

  const next = new Set(nextIds)
  const joined = joinedIdsRef.current

  for (const id of next) {
    if (joined.has(id)) continue
    joined.add(id)
    connection.invoke('JoinTrip', id)
      .then((ok) => {
        if (!ok) {
          joined.delete(id)
          console.warn(`El servidor rechazó unirse al viaje ${id}.`)
        }
      })
      .catch((error) => {
        joined.delete(id)
        console.warn(`No se pudo unir al canal del viaje ${id}.`, error)
      })
  }

  for (const id of Array.from(joined)) {
    if (next.has(id)) continue
    joined.delete(id)
    connection.invoke('LeaveTrip', id)
      .catch((error) => console.warn(`No se pudo salir del canal del viaje ${id}.`, error))
  }
}
