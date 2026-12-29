import Modal from './Modal'
import TripChat from './TripChat'

// Chat del viaje en ventana modal (historial del pasajero y listas del chofer).
export default function TripChatModal({ trip, currentUserId, latestMessage, onClose }) {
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

      <TripChat
        trip={trip}
        currentUserId={currentUserId}
        latestMessage={latestMessage}
        focusOnMount
      />
    </Modal>
  )
}
