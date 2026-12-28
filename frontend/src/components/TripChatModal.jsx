import { useEffect, useRef, useState } from 'react'
import { api } from '../api'
import { senderRoleLabel } from '../labels'
import Modal from './Modal'

function formatTimestamp(value) {
  if (!value) return '—'
  const date = new Date(value)
  if (Number.isNaN(date.getTime())) return '—'
  return date.toLocaleString('es-CR', { dateStyle: 'short', timeStyle: 'short' })
}

// Chat de texto de un viaje activo. No incluye grabación ni reproducción de
// audio: solo carga y envía mensajes de texto por los endpoints existentes.
export default function TripChatModal({ trip, currentUserId, latestMessage, onClose }) {
  const [messages, setMessages] = useState([])
  const [loading, setLoading] = useState(true)
  const [loadError, setLoadError] = useState('')
  const [draft, setDraft] = useState('')
  const [sending, setSending] = useState(false)
  const [sendError, setSendError] = useState('')
  const listRef = useRef(null)

  async function loadMessages() {
    setLoading(true)
    setLoadError('')
    try {
      const list = await api.tripMessages(trip.id)
      setMessages(Array.isArray(list) ? list : [])
    } catch (reason) {
      setLoadError(reason?.message || 'No se pudieron cargar los mensajes.')
    } finally {
      setLoading(false)
    }
  }

  useEffect(() => {
    setMessages([])
    setDraft('')
    setSendError('')
    loadMessages()
  }, [trip.id])

  // Mensajes recibidos por SignalR mientras el modal está abierto.
  useEffect(() => {
    if (!latestMessage || latestMessage.tripId !== trip.id) return
    setMessages((current) => (
      current.some((item) => item.id === latestMessage.id) ? current : [...current, latestMessage]
    ))
  }, [latestMessage, trip.id])

  // Mantiene visible el mensaje más reciente.
  useEffect(() => {
    const node = listRef.current
    if (node) node.scrollTop = node.scrollHeight
  }, [messages, loading])

  async function handleSubmit(event) {
    event.preventDefault()
    const text = draft.trim()
    if (!text || sending) return

    setSending(true)
    setSendError('')
    try {
      const saved = await api.sendTripMessage(trip.id, text)
      if (saved) {
        setMessages((current) => (
          current.some((item) => item.id === saved.id) ? current : [...current, saved]
        ))
      }
      setDraft('')
    } catch (reason) {
      setSendError(reason?.message || 'No se pudo enviar el mensaje.')
    } finally {
      setSending(false)
    }
  }

  const canSend = draft.trim().length > 0 && !sending && !loading

  return (
    <Modal labelledBy="trip-chat-title" className="chat-modal" onClose={onClose}>
      <div className="modal-header">
        <div>
          <p className="eyebrow">Chat del viaje</p>
          <h2 id="trip-chat-title">{trip.zone}</h2>
        </div>
        <button type="button" className="modal-close" aria-label="Cerrar chat" onClick={onClose}>×</button>
      </div>
      <p className="muted chat-address">{trip.exactAddress}</p>

      <div
        ref={listRef}
        className="chat-messages"
        role="log"
        aria-live="polite"
        aria-busy={loading ? 'true' : 'false'}
      >
        {loading ? (
          <p className="empty" role="status">Cargando mensajes…</p>
        ) : loadError ? (
          <div className="feedback error" role="alert">
            <p>{loadError}</p>
            <div className="button-row">
              <button type="button" className="outline small" onClick={loadMessages}>Reintentar</button>
            </div>
          </div>
        ) : messages.length === 0 ? (
          <p className="empty">No hay mensajes todavía. Escribe el primero.</p>
        ) : (
          messages.map((message) => {
            const isOwn = message.senderId === currentUserId
            return (
              <article
                key={message.id}
                className={isOwn ? 'chat-message chat-message--own' : 'chat-message'}
              >
                <header>
                  <strong>
                    {senderRoleLabel(message.senderRole)}{isOwn ? ' (tú)' : ''}
                  </strong>
                  <time dateTime={message.createdAtUtc}>{formatTimestamp(message.createdAtUtc)}</time>
                </header>
                {message.text && <p>{message.text}</p>}
                {!message.text && (message.hasAudio || message.audioData) && (
                  <p className="muted">Mensaje de audio (solo texto disponible en esta vista).</p>
                )}
              </article>
            )
          })
        )}
      </div>

      {sendError && <div className="feedback error" role="alert">{sendError}</div>}

      <form className="chat-form" onSubmit={handleSubmit}>
        <label>
          Mensaje
          <textarea
            data-autofocus
            rows="2"
            maxLength="1000"
            value={draft}
            placeholder="Escribe un mensaje…"
            onChange={(event) => setDraft(event.target.value)}
            disabled={sending || loading}
          />
        </label>
        <button type="submit" className="primary" disabled={!canSend}>
          {sending ? 'Enviando…' : 'Enviar'}
        </button>
      </form>
    </Modal>
  )
}
