import test from 'node:test'
import assert from 'node:assert/strict'
import { authorizedJob, initialPanel, observationPlan, toggleFilter } from '../src/communityModel.ts'
import { invalidField, layerFrame, layerGroups, moveItem, tableRows, toggleItem } from '../src/communityDashboardModel.ts'

test('dashboard state spans tabs, omits static content and belongs to one plugin', () => {
  const view = { source: 'dashboard', tabs: [
    { blocks: [
      { key: 'on', kind: 'toggle', initial: false }, { key: 'size', kind: 'number', initial: 0 },
      { key: 'item', kind: 'select', initial: 1 }, { key: 'memo', kind: 'text', initial: '' },
      { key: 'tasks', kind: 'checklist' }, { key: 'order', kind: 'queue', choices: ['x', 'y', 'z'] },
    ] },
    { blocks: [
      { key: 'constructor', kind: 'codex' }, { key: 'watch', kind: 'codex' },
      { key: 'layers', kind: 'map' }, { key: 'data', kind: 'table' }, { key: 'intro', kind: 'note' },
    ] },
  ] }
  const program = { schemaVersion: 2, view, actions: {} }
  const state = initialPanel({ program })
  assert.deepEqual(state, { on: false, size: 0, item: 1, memo: '', tasks: [], order: [0, 1, 2],
    constructor: [], watch: [], layers: [] })
  state.watch.push('02A')
  state.layers.push('part_b')
  assert.deepEqual(state.constructor, [])
  assert.deepEqual(initialPanel({ program }).watch, [])
  assert.deepEqual(initialPanel({ program, state }).layers, ['part_b'])
  assert.deepEqual(initialPanel({ program: { view: { source: 'codex' } } }), [])
})

test('free input matches integer bounds and Unicode scalar limits', () => {
  const number = { kind: 'number', min: 1, max: 10 }
  for (const value of [NaN, 0, 1.5, 11]) assert.ok(invalidField(number, value))
  for (const value of [1, 10]) assert.ok(!invalidField(number, value))
  const text = { kind: 'text' }
  for (const value of ['', '🌱'.repeat(80)]) assert.ok(!invalidField(text, value))
  for (const value of ['   ', '🌱'.repeat(81), 'a\n', '\u0085', '\u202e', '\u2069']) assert.ok(invalidField(text, value))
})

test('queue moves preserve permutation and selections toggle by persistent id', () => {
  const order = [2, 0, 1]
  assert.deepEqual(moveItem(order, 0, 2), [0, 1, 2])
  assert.deepEqual(moveItem(order, 2, 1), [2, 1, 0])
  assert.deepEqual(order, [2, 0, 1])
  assert.deepEqual(toggleItem(toggleItem(['b'], 'a'), 'b'), ['a'])
  assert.deepEqual(toggleItem([2, 0], 2), [0])
  assert.deepEqual(toggleFilter(['owned', 'watched'], 'unowned'), ['watched', 'unowned'])
  assert.deepEqual(toggleFilter(['variant'], 'normal'), ['normal'])
})

test('table searches every column, applies stable numeric ordering and leaves source intact', () => {
  const rows = [['A', '10'], ['ab', '2'], ['ac', '2'], ['x', '1']]
  assert.deepEqual(tableRows(rows, ' A ', { column: 1, descending: false }), [rows[1], rows[2], rows[0]])
  assert.deepEqual(tableRows(rows, '1', { column: 1, descending: true }), [rows[0], rows[3]])
  assert.equal(rows[0][1], '10')
})

test('preview separates atlases and versions, includes extrema and fits isolated pins', () => {
  const pin = { mapId: 'felis', mapVersion: '1', points: [[0, 0]] }
  const line = { ...pin, points: [[1, 2], [32768, 32768]] }
  const groups = layerGroups([pin, { ...pin, mapVersion: '2' }, { ...pin, mapId: 'sprout-valley' }, line])
  assert.equal(groups.length, 3)
  assert.deepEqual(groups[0], [pin, line])
  for (const group of groups) {
    const [x, y, width, height] = layerFrame(group).viewBox.split(' ').map(Number)
    for (const [a, b] of group.flatMap(layer => layer.points))
      assert.ok(a > x && a < x + width && b > y && b < y + height)
  }
})

test('observation plan exposes additional page and enemy signals', () => {
  const end = { op: 'finish' }
  const base = { timeoutMs: 100, onTimeout: 'end' }
  const { steps } = observationPlan({ entry: 'mail', nodes: {
    mail: { ...base, op: 'scene.wait', page: 'ap.mail', onMatch: 'pages' },
    pages: { ...base, op: 'scene.select', routes: { 'ap.daily': 'enemy', 'ap.title': 'end' } },
    enemy: { ...base, op: 'scene.match', where: { enemyBar: true }, onMatch: 'end' }, end,
  } }, {})
  assert.deepEqual(steps.flatMap(([, step]) => step.pages), ['ap.mail', 'ap.daily', 'ap.title', 'ap.world'])
  assert.equal(steps[2][1].where.enemyBar, true)
})

test('restore removes unavailable watches across dashboard tabs without editing the saved snapshot', () => {
  const program = { view: { source: 'dashboard', tabs: [
    { blocks: [{ kind: 'codex', key: 'watch' }, { kind: 'map', key: 'layers' }] },
    { blocks: [{ kind: 'codex', key: 'other' }, { kind: 'queue', key: 'order' }] },
  ] } }
  const state = Object.freeze({ watch: ['02A', 'gone', '01'], other: ['gone'], layers: ['gone'], order: [1, 0] })
  const entries = [{ id: '01' }, { id: '02A' }]
  const restored = initialPanel({ program, entries, state })
  assert.deepEqual(restored, { watch: ['02A', '01'], other: [], layers: ['gone'], order: [1, 0] })
  assert.deepEqual(state.watch, ['02A', 'gone', '01'])
  assert.strictEqual(initialPanel({ program, entries, state: restored }), restored)
  assert.strictEqual(initialPanel({ program, state }), state)
  assert.deepEqual(initialPanel({ program, state, entries: [] }).watch, [])
})

test('standalone codex prunes stale watches only with a catalog and preserves drafts', () => {
  const program = { view: { source: 'codex' } }
  const state = Object.freeze(['02A', 'gone', '01'])
  const entries = [{ id: '01' }, { id: '02A' }]
  const restored = initialPanel({ program, entries, state })
  assert.deepEqual(restored, ['02A', '01'])
  assert.strictEqual(initialPanel({ program, entries, state: restored }), restored)
  assert.strictEqual(initialPanel({ program, state }), state)
  assert.deepEqual(initialPanel({ program, entries: [], state }), [])
  const draft = [[1, 0]]
  assert.strictEqual(initialPanel({ program: { view: { source: 'draft' } }, entries: [], state: draft }), draft)
})

test('authorization accepts only the selected source, digest and plan and preserves the native job', () => {
  const row = { source: 'local', item: { digest: 'abc' } }
  const job = { plugin: 'home', community: { source: 'local', digest: 'abc', plan: 'mill' } }
  assert.strictEqual(authorizedJob(job, row, 'mill'), job)
  assert.throws(() => authorizedJob(job, row, 'hatch'))
  assert.throws(() => authorizedJob(job, { ...row, source: 'hub' }, 'mill'))
  assert.throws(() => authorizedJob(job, { ...row, item: { digest: 'def' } }, 'mill'))
  assert.throws(() => authorizedJob({ plugin: 'home' }, row, 'mill'))
  assert.throws(() => authorizedJob({ program: {} }, row, 'mill'))
})
