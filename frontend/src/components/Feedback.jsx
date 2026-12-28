export default function Feedback({ error, notice }) {
  if (!error && !notice) return null

  return (
    <>
      {error && <div className="feedback error" role="alert">{error}</div>}
      {notice && <div className="feedback success" role="status" aria-live="polite">{notice}</div>}
    </>
  )
}
