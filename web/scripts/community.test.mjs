import test from 'node:test'
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { calculate } from './community-calculate.mjs'
import { defaults, validArgs, observationPlan, initialPresets, initialPanel, copyDraft, codexCards } from '../src/communityModel.ts'

test('draft copies and new panels own independent slots', () => {
  const panel = { program: { view: { source: 'draft', slots: 4, groups: ['A', 'B'] } } }
  const initial = initialPanel(panel)
  assert.equal(initial[0].length, 8)
  initial[0][5] = 2
  const drafts = copyDraft(initial, 0)
  drafts[1][5] = 3
  assert.equal(drafts[0][5], 2)
  assert.equal(initialPanel(panel)[0][5], 0)
  assert.deepEqual(initialPanel({ ...panel, state: drafts }), drafts)
})
test('catalog filters compose with search and preserve the underlying order', () => {
  const rows = [
    { id: '01', name: 'Z', element: 'A', owned: true, skillGoal: 30, skillCount: 30, reached: true },
    { id: '02A', name: 'Y', element: 'B', owned: false, isVariant: true, skillGoal: 50, skillCount: 0, needsStarBond: true },
  ]
  assert.deepEqual(codexCards(rows, ['02A'], '2a', ['watched','unowned','variant','needStarBond','unreached'], 'id'), [rows[1]])
  assert.deepEqual(codexCards(rows, [], '', [], 'missing').map(r => r.id), ['02A', '01'])
  assert.deepEqual(codexCards(rows, [], 'a', ['owned','normal'], 'name'), [rows[0]])
  assert.deepEqual(codexCards(rows, [], '', ['watched'], 'name'), [])
  assert.deepEqual(rows.map(r => r.id), ['01','02A'])
})

function sample(file) {
  return JSON.parse(readFileSync(new URL('../../docs/workshop-plugin/' + file + '.json', import.meta.url), 'utf8'))
}
const program = sample('material-plan/plugin')
for (const [key, changes, expected] of sample('calculations')) {
  test('community calculation ' + key + JSON.stringify(changes), () => {
    const action = program.actions[key]
    const args = { ...defaults(action), ...changes }
    assert.ok(validArgs(action, args))
    assert.deepEqual(calculate(action, args).values, expected)
  })
}
test('presets preserve zero, false and independent edits across actions', () => {
  const presets = { plan: [{ ...defaults(program.actions.plan), owned: 0 }] }
  const data = initialPresets({ program, presets })
  assert.equal(data.plan[0].owned, 0)
  assert.equal(data.plan[0].double, false)
  data.plan[0].owned = 1
  assert.equal(presets.plan[0].owned, 0)
  assert.equal(data.budget[0].owned, 27)
  for (const rate of [0, NaN, 1.5, false, 1001]) assert.equal(validArgs(program.actions.plan, { ...data.plan[0], rate }), false)
})
test('preview does not run observations', () => {
  const { go, review } = sample('goto-check/plugin').actions
  for (const action of [go, review]) assert.throws(() => calculate(action, defaults(action)), /community.permission/)
  assert.throws(() => calculate(sample('map-check/plugin').actions.near, { radius: 10 }), /community.permission/)
  assert.throws(() => calculate(sample('patrol-request/plugin').actions.request, {}), /community.permission/)
  assert.throws(() => calculate(sample('world-ready/plugin'), { waitMs: 1000 }), /community.permission/)
  assert.throws(() => calculate(sample('scene-guide/plugin').actions.locate, { waitMs: 1000 }), /community.permission/)
  assert.throws(() => calculate(sample('world-signals/plugin').actions.onFoot, {}), /community.permission/)
})
test('map target uses numeric parameters and includes outside and timeout paths', () => {
  const { near, locate } = sample('map-check/plugin').actions
  const plan = observationPlan(near, { radius: 50 })
  assert.equal(plan.budget, 10000)
  assert.deepEqual(plan.steps[0][1], { pages: ['ap.world'], ms: 5000, frames: 2, attempts: 2,
    nav: { mapId: 'sprout-valley', mapVersion: '1', target: { x: 961.49213404, y: 557.65174876, radiusM: 50 } } })
  near.nodes.far = { ...locate.nodes.find, onMatch: 'nearby' }
  assert.equal(observationPlan(near, { radius: 50 }).budget, 15000)
  assert.deepEqual(plan.patrols, [])
})
test('a terminal patrol is visible even when the action needs no capture', () => {
  const { request, nearStart } = sample('patrol-request/plugin').actions
  const patrols = [{ mapId: 'sprout-valley', routeId: 'builtin-23c77363242e' }]
  assert.deepEqual(observationPlan(request, {}), { budget: 0, steps: [], patrols, destinations: [], rewards: [], results: [] })
  assert.deepEqual(observationPlan(nearStart, {}).patrols, patrols)
  assert.equal(observationPlan(nearStart, {}).budget, 5000)
})
test('daily and mail always require the host and each has its own result source', () => {
  const { actions } = sample('reward-check/plugin')
  for (const category of ['daily', 'mail']) {
    const run = actions[category], read = actions[category + 'Result']
    assert.deepEqual(observationPlan(run, {}), { budget: 0, steps: [], patrols: [], destinations: [], rewards: [category], results: [] })
    assert.deepEqual(observationPlan(read, defaults(read)).results, [{ action: category, node: 'claim', maxAgeSec: 900 }])
    for (const action of [run, read]) assert.throws(() => calculate(action, defaults(action)), /community.permission/)
  }
})
test('ground destination follows actual arguments and has no observation budget', () => {
  const { go, review } = sample('goto-check/plugin').actions
  const plan = observationPlan(go, { x: 123, y: 456, radius: 12 })
  assert.deepEqual(plan.destinations, [{ mapId: 'sprout-valley', mapVersion: '1', target: { x: 123, y: 456, radiusM: 12 } }])
  assert.equal(plan.budget, 0)
  assert.deepEqual(observationPlan(review, defaults(review)).results, [{ action: 'go', node: 'move', maxAgeSec: 900 }])
})
test('task results inspect all tails, preserving the fresh position check and the second confirmation', () => {
  const { follow, review } = sample('patrol-followup/plugin').actions
  const plan = observationPlan(follow, {})
  assert.equal(plan.budget, 5000)
  assert.deepEqual(plan.steps.map(([id]) => id), ['near'])
  assert.deepEqual(plan.patrols, [{ mapId: 'sprout-valley', routeId: 'builtin-23c77363242e' }])
  assert.deepEqual(observationPlan(review, {}).results, [{ action: 'follow', node: 'offer', maxAgeSec: 3600 }])
})
test('world conditions keep false values and include the mismatch branch in the budget', () => {
  const { battle, onFoot } = sample('world-signals/plugin').actions
  assert.equal(observationPlan(battle, defaults(battle)).budget, 6000)
  assert.deepEqual(observationPlan(onFoot, {}).steps, [['watch', {
    pages: ['ap.world'], frames: 3, attempts: 2, ms: 5000, where: { skillHud: true, mounted: false, combat: false },
  }]])
  battle.nodes.absent = { ...onFoot.nodes.watch, onMatch: 'seen' }
  assert.equal(observationPlan(battle, { waitMs: 10000 }).budget, 30000)
})
test('scene budgets follow the longest path including retries and shared destinations', () => {
  const { locate, back } = sample('scene-guide/plugin').actions
  assert.equal(observationPlan(locate, defaults(locate)).budget, 6000)
  const plan = observationPlan(back, defaults(back))
  assert.equal(plan.budget, 22000)
  assert.deepEqual(plan.steps.map(([key]) => key), ['start', 'watch'])
  assert.deepEqual(plan.steps[0][1].pages, ['ap.world', 'ap.menu', 'ap.map', 'ap.region'])
  assert.equal(observationPlan(back, { returnMs: 10000 }).budget, 30000)
  assert.equal(observationPlan(program.actions.plan, defaults(program.actions.plan)).steps.length, 0)
})
test('old world check still requests one frame and one attempt', () => {
  const world = sample('world-ready/plugin')
  assert.deepEqual(observationPlan(world, { waitMs: 2500 }).steps[0][1],
    { pages: ['ap.world'], frames: 1, attempts: 1, ms: 2500 })
})
