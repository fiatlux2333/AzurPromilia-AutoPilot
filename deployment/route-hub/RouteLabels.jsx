import React from 'react'
import { Compass, Folder, Route, Swords } from 'lucide-react'

// Published summaries carry type. Import and edit use the original route purpose.
export function routeType(route) {
  switch (route.purpose ?? 'patrol') {
    case 'patrol': return '巡航'
    case 'farm_shiny':
    case 'farm_mixed': return '刷闪'
    default: return '其他'
  }
}

export function RouteTag({ type, count }) {
  const patrol = type === '巡航', farm = type === '刷闪'
  const Icon = patrol ? Compass : farm ? Swords : Route
  return <span className={'route-tag ' + (patrol ? 'patrol' : farm ? 'farm' : '')}>
    <Icon size={14} aria-hidden="true" />
    {type}{count != null && ' ' + count + ' 条'}
  </span>
}

export function RouteLabels({ item }) {
  if (item.pack) return null
  const totals = new Map()
  for (const line of item.lines) totals.set(line.type, (totals.get(line.type) || 0) + 1)
  const mixed = totals.size > 1
  return <span className="route-labels">
    {[...totals].map(([type, count]) => <RouteTag key={type} type={type} count={mixed ? count : null} />)}
    {item.folder && <span className="route-tag">
      <Folder size={14} aria-hidden="true" />文件夹{!mixed && ' · ' + item.lines.length + ' 条'}
    </span>}
  </span>
}
