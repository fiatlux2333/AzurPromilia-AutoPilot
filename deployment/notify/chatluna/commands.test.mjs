import assert from 'node:assert/strict'
import test from 'node:test'
import { command, delivery, identity } from './commands.mjs'

const session = { platform: 'onebot', guildId: '10001', channelId: '10001', selfId: '10002', userId: '10003' }
const groups = new Set(['10001'])

test('ChatLuna plain prefix and independent default slash prefix', () => {
  assert.equal(command('apap 帮助', 'apap').op, 'help')
  assert.equal(command('/apap 帮助', 'apap'), null)
  assert.equal(command('apap 帮助'), null)
  assert.equal(command('/apap 帮助').op, 'help')
  assert.equal(command('apapnext', 'apap'), null)
  assert.equal(command('聊聊 apap 帮助', 'apap'), null)
  assert.deepEqual(command('APAP 绑定 abcdef23', 'apap'), { op: 'bind', code: 'ABCDEF23' })
  assert.equal(command('apap 绑定 ABCDEFGH 123456', 'apap').op, 'usage')
  assert.equal(command('apap 解绑 10002', 'apap').op, 'help')
  for (const [v, op] of Object.entries({ 解绑:'unbind', 开启:'enable', 关闭:'disable', 状态:'status' }))
    assert.equal(command('apap ' + v, 'apap').op, op)
})

test('bound group and actual sender only', () => {
  assert.deepEqual(identity(session, groups), { bot: '10002', user: '10003', group: '10001' })
  for (const patch of [{ isDirect: true }, { platform: 'discord' }, { userId: '10002' },
    { userId: 'all' }, { guildId: '10004', channelId: '10004' }, { channelId: '10005' }])
    assert.equal(identity({ ...session, ...patch }, groups), null)
})

test('fixed mention target and fixed text only', () => {
  const valid = { state: 'delivery', id: 1, ...identity(session, groups), count: 2, action: 'skip', map: 'felis', expires: 100 }
  assert.match(delivery(valid, groups, 90), /弗利斯城邦/)
  assert.doesNotMatch(delivery({ ...valid, map: '<at type="all"/>' }, groups, 90), /at type/)
  assert.equal(delivery(valid, groups, 100), null)
  assert.equal(delivery({ ...valid, user: 'all' }, groups, 90), null)
  assert.equal(delivery({ ...valid, group: '10004' }, groups, 90), null)
})
