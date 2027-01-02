import test from 'node:test'
import assert from 'node:assert/strict'
import { sessionControlAction, sessionMouseHint } from '../src/model.ts'
import labels from '../src/zh-CN.json' with { type: 'json' }

test('session F12 toggles manual control without resuming a task', () => {
  assert.equal(sessionControlAction('toggle', false, null, false), 'take')
  assert.equal(sessionControlAction('toggle', true, null, false), 'release')
  assert.equal(sessionControlAction('toggle', false, null, true), undefined)
  assert.equal(sessionControlAction('toggle', true, null, true), 'release')
})

test('native release only synchronizes the page, even if the takeover has not returned', () => {
  assert.equal(sessionControlAction('release', false, null, false), undefined)
  assert.equal(sessionControlAction('release', true, null, false), 'released')
  assert.equal(sessionControlAction('release', true, 'launch', false), 'released')
  assert.equal(sessionControlAction('release', false, 'take', true), 'released')
})

test('F12 cancels an outstanding manual takeover or active launcher immediately', () => {
  assert.equal(sessionControlAction('toggle', true, 'launch', true), 'release')
  assert.equal(sessionControlAction('toggle', false, 'take', true), 'release')
  for (const input of ['toggle', 'release']) {
    assert.equal(sessionControlAction(input, false, 'launch', false), undefined)
    assert.equal(sessionControlAction(input, true, 'release', false), undefined)
    assert.equal(sessionControlAction(input, true, 'resume', false), undefined)
  }
})

test('session status reports capture or the reason it is unavailable', () => {
  assert.equal(sessionMouseHint(undefined), 'mouse.sync')
  assert.equal(sessionMouseHint({ captured: false }), 'mouse.waitGame')
  assert.equal(sessionMouseHint({ captured: true }), 'session.viewActive')
  assert.equal(sessionMouseHint({ captured: true, windowCursor: true }), 'session.windowActive')
  assert.ok(labels['session.windowActive'])
  for (const reason of ['mouse.turnFailed', 'mouse.focus', 'mouse.waitGame', 'mouse.hook',
    'mouse.centerFailed', 'mouse.occupied', 'mouse.bounds']) {
    assert.equal(sessionMouseHint({ captured: false, reason }), reason)
    assert.ok(labels[reason])
  }
  assert.equal(sessionMouseHint({ captured: true, reason: 'mouse.hook' }), 'mouse.hook')
  assert.ok(labels['session.viewActive'])
})
