// Offline preview of validated local actions only. No device, bridge or script evaluation.
function value(e, args) {
  if (typeof e !== 'object') return e
  if ('param' in e) return args[e.param]
  const x = value(e.left, args)
  const y = value(e.right, args)
  switch (e.fn) {
    case 'add': return x + y
    case 'sub': return x - y
    case 'mul': return x * y
    case 'min': return Math.min(x, y)
    case 'max': return Math.max(x, y)
    case 'ceilDiv': return Math.ceil(x / y)
    case 'gte': return x >= y
    default: throw new Error('community.schema')
  }
}

export function calculate(action, args) {
  let key = action.entry
  for (let i = 0; i < 128; ++i) {
    const node = action.nodes[key]
    if (node.op === 'finish') return {
      status: node.status, values: Object.fromEntries(Object.entries(node.values).map(([k, v]) => [k, value(v, args)])),
    }
    if (node.op !== 'branch') throw new Error('community.permission')
    key = value(node.condition, args) ? node.onTrue : node.onFalse
  }
  throw new Error('community.graph')
}
