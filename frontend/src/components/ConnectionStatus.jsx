const STATUS_LABEL = {
  connected: 'Conectado',
  reconnecting: 'Reconectando…',
  disconnected: 'Desconectado',
}

const STATUS_TITLE = {
  connected: 'Tiempo real activo.',
  reconnecting: 'La conexión en tiempo real se interrumpió; reintentando…',
  disconnected: 'Sin conexión en tiempo real. Usa Actualizar para recargar.',
}

// Indicador discreto del estado del hub SignalR (Conectado/Reconectando/Desconectado).
export default function ConnectionStatus({ state = 'disconnected' }) {
  const key = STATUS_LABEL[state] ? state : 'disconnected'

  return (
    <span
      className={`connection-status connection-${key}`}
      role="status"
      aria-live="polite"
      title={STATUS_TITLE[key]}
    >
      {STATUS_LABEL[key]}
    </span>
  )
}
