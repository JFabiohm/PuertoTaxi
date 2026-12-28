export default function DataTable({ headers, rows = [], empty = 'Sin datos.', loading = false }) {
  if (loading) return <p className="empty" role="status">Cargando información…</p>
  if (rows.length === 0) return <p className="empty">{empty}</p>

  return (
    <div className="table-wrap">
      <table>
        <thead>
          <tr>
            {headers.map((header) => <th key={header} scope="col">{header}</th>)}
          </tr>
        </thead>
        <tbody>
          {rows.map((row, rowIndex) => (
            <tr key={rowIndex}>
              {row.map((cell, cellIndex) => (
                <td key={cellIndex} data-label={headers[cellIndex] || ''}>{cell}</td>
              ))}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}
