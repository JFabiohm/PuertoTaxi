export default function Brand({ title, eyebrow = 'Un Taxi Rojo · Puntarenas' }) {
  return (
    <div className="brand-block">
      <img className="brand-logo" src="/icon.svg" alt="" width="52" height="52" />
      <div>
        <p className="eyebrow">{eyebrow}</p>
        <h1>{title}</h1>
      </div>
    </div>
  )
}
