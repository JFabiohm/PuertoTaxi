import { PAYMENT_OPTIONS, UNIT_TYPE_OPTIONS, ZONES } from '../labels'

// Formulario de solicitud compartido entre la landing pública y el panel del
// pasajero. Envía siempre los valores crudos que espera la API.
export default function TripRequestForm({
  trip,
  onChange,
  onSubmit,
  submitLabel = 'Solicitar taxi',
  disabled = false,
}) {
  const updateField = (field) => (event) => onChange({ ...trip, [field]: event.target.value })

  return (
    <form onSubmit={onSubmit} className="form-stack">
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
