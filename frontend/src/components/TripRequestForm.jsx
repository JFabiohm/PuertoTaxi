import { useState } from 'react'
import { PAYMENT_OPTIONS, UNIT_TYPE_OPTIONS, ZONES } from '../labels'
import { isValidCoordinatePair } from '../location'
import LocationPicker from './LocationPicker'

// Formulario de solicitud compartido entre la landing pública y el panel del
// pasajero. Envía siempre los valores crudos que espera la API.
export default function TripRequestForm({
  trip,
  onChange,
  onSubmit,
  submitLabel = 'Solicitar taxi',
  disabled = false,
}) {
  const [attemptedSubmit, setAttemptedSubmit] = useState(false)
  const updateField = (field) => (event) => onChange({ ...trip, [field]: event.target.value })
  const hasLocation = isValidCoordinatePair(trip.pickupLatitude, trip.pickupLongitude)
  const showLocationError = attemptedSubmit && !hasLocation

  function handleSubmit(event) {
    if (!hasLocation) {
      event.preventDefault()
      setAttemptedSubmit(true)
      return
    }
    setAttemptedSubmit(false)
    onSubmit(event)
  }

  function handleLocationChange(coords) {
    onChange({
      ...trip,
      pickupLatitude: coords.latitude,
      pickupLongitude: coords.longitude,
    })
  }

  return (
    <form onSubmit={handleSubmit} className="form-stack">
      <label>
        Zona
        <select value={trip.zone} onChange={updateField('zone')} disabled={disabled}>
          {ZONES.map((zone) => <option key={zone} value={zone}>{zone}</option>)}
        </select>
      </label>

      <label>
        Tipo de unidad
        <select value={trip.unitType} onChange={updateField('unitType')} disabled={disabled}>
          {UNIT_TYPE_OPTIONS.map((option) => (
            <option key={option.value} value={option.value}>{option.label}</option>
          ))}
        </select>
      </label>

      <LocationPicker
        latitude={trip.pickupLatitude}
        longitude={trip.pickupLongitude}
        onChange={handleLocationChange}
        disabled={disabled}
        errorId={showLocationError ? 'pickup-location-error' : undefined}
      />

      {showLocationError && (
        <p id="pickup-location-error" className="feedback error" role="alert">
          Marca la ubicación de recogida en el mapa antes de solicitar el taxi.
        </p>
      )}

      <label>
        Dirección exacta
        <textarea
          required
          maxLength="250"
          value={trip.exactAddress}
          onChange={updateField('exactAddress')}
          placeholder="Punto de referencia, calle, casa..."
          disabled={disabled}
        />
      </label>

      <div className="form-row">
        <label>
          Método de pago
          <select value={trip.paymentMethod} onChange={updateField('paymentMethod')} disabled={disabled}>
            {PAYMENT_OPTIONS.map((option) => (
              <option key={option.value} value={option.value}>{option.label}</option>
            ))}
          </select>
        </label>

        <label className="field-checkbox">
          <input
            type="checkbox"
            checked={trip.hasPet}
            onChange={(event) => onChange({ ...trip, hasPet: event.target.checked })}
            disabled={disabled}
          />
          ¿Lleva mascota?
        </label>
      </div>

      <button type="submit" className="primary" disabled={disabled}>{submitLabel}</button>
    </form>
  )
}
