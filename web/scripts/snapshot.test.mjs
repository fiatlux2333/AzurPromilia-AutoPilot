import test from 'node:test'
import assert from 'node:assert/strict'
import { acceptsSnapshot } from '../src/model.ts'

test('egg resumes ownership after home and accepts both pause and stop', () => {
  const egg = { runId: 5369, plugin: 'egg', state: 'running', snapshotSequence: 100 }
  const home = { runId: 5371, plugin: 'home', state: 'running', snapshotSequence: 101 }
  const paused = { ...egg, state: 'paused', snapshotSequence: 102 }
  const stopped = { ...egg, state: 'stopped', snapshotSequence: 103 }
  assert.ok(acceptsSnapshot(undefined, egg))
  assert.ok(acceptsSnapshot(egg, home))
  assert.ok(acceptsSnapshot(home, paused))
  assert.ok(acceptsSnapshot(paused, stopped))
  for (const late of [egg, home, paused, stopped, { runId: 0, snapshotSequence: 99 }])
    assert.equal(acceptsSnapshot(stopped, late), false)
})

test('a restarted child can reset runId but cannot roll back the shared clock', () => {
  const previous = { runId: 5371, snapshotSequence: 9000 }
  const child = { runId: 0, snapshotSequence: 9001 }
  assert.ok(acceptsSnapshot(previous, child))
  assert.equal(acceptsSnapshot(child, previous), false)
  for (const snapshotSequence of [undefined, null, NaN, Infinity, 1, '9002'])
    assert.equal(acceptsSnapshot(child, { runId: 6000, snapshotSequence }), false)
})

test('legacy ordering applies only until the first sequenced snapshot', () => {
  const legacy = { runId: 5371 }
  assert.ok(acceptsSnapshot(undefined, legacy))
  assert.ok(acceptsSnapshot(legacy, legacy))
  assert.ok(acceptsSnapshot(legacy, { runId: 0 }))
  assert.equal(acceptsSnapshot(legacy, { runId: 5369 }), false)
  assert.ok(acceptsSnapshot(legacy, { runId: 5369, snapshotSequence: 1 }))
})
