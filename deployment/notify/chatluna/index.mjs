import { createRequire } from 'node:module'
import { join } from 'node:path'
import { readFileSync } from 'node:fs'
import { setTimeout as sleep } from 'node:timers/promises'
import { command, identity, replies, delivery } from './commands.mjs'

const host = createRequire(join(process.cwd(), 'package.json'))
const { h } = host('@satorijs/core')
const { Schema } = host('@chatluna/schema')
export const name = 'apap-notify'
export const inject = ['satori']
export const Config = Schema.object({
  groups: Schema.array(Schema.string()).required().description('允许绑定和接收提醒的 QQ 群'),
  endpoint: Schema.string().required().description('APAP 中转服务的 HTTPS 根地址，末尾为 /api/notify/v1/')
})

export function apply(ctx, config) {
  const endpoint = new URL(config.endpoint)
  const groups = new Set(config.groups)
  const key = readFileSync(join(process.cwd(), 'data/.apap-notify/adapter.key'), 'utf8').trim()
  if (endpoint.protocol !== 'https:' || !endpoint.pathname.endsWith('/api/notify/v1/') ||
      !groups.size || key.length < 40) throw new Error('APAP adapter configuration')
  const stop = new AbortController()
  const cooldown = new Map()
  const sent = new Map()

  async function call(path, payload) {
    const response = await fetch(new URL('bot/' + path, endpoint), {
      method: 'POST', redirect: 'error',
      headers: { 'content-type': 'application/json', authorization: 'Bearer ' + key },
      body: JSON.stringify(payload), signal: AbortSignal.any([stop.signal, AbortSignal.timeout(9000)])
    })
    if (!response.ok) throw new Error('APAP service ' + response.status)
    return response.json()
  }

  // Prepend before ChatLuna's terminal chat middleware. Consume only this command namespace.
  ctx.middleware(async (s, next) => {
    const account = identity(s, groups)
    if (!account) return next()
    const parsed = command(s.content, 'apap')
    if (!parsed) return next()
    const now = Date.now()
    for (const [id, until] of cooldown) if (until <= now) cooldown.delete(id)
    const sender = account.group + '/' + account.user
    if (cooldown.has(sender) || cooldown.has(account.group)) return
    cooldown.set(sender, now + 2500)
    cooldown.set(account.group, now + 700)
    let state = parsed.op
    if (state !== 'help' && state !== 'usage') {
      try {
        const nick = state === 'bind' ? String(s.event?.member?.nick || s.event?.user?.name || '').slice(0, 32) : ''
        state = (await call('command', { ...account, ...parsed, nick })).state
      } catch { state = 'error' }
    }
    if (stop.signal.aborted) return
    try { await s.send([h.at(account.user), h.text(' ' + (replies[state] ?? replies.error))]) }
    catch { ctx.logger.warn('APAP command reply failed') }
  }, true)

  async function poll() {
    let online = false
    let wait = 0
    while (!stop.signal.aborted) {
      if (wait) await sleep(wait, undefined, { signal: stop.signal })
      try {
        const job = await call('take', {})
        if (!online) ctx.logger.info('APAP notify relay connected')
        online = true
        wait = 5000
        const now = Math.floor(Date.now() / 1000)
        for (const [id, until] of sent) if (until <= now) sent.delete(id)
        const message = delivery(job, groups, now)
        if (!message || stop.signal.aborted) continue
        const bot = [...ctx.bots].find(b => b.platform === 'onebot' && b.selfId === job.bot && b.isActive)
        if (!bot) continue
        if (!sent.has(job.id)) {
          const ids = await bot.sendMessage(job.group, [h.at(job.user), h.text(message)], job.group)
          if (!ids?.length) continue
          sent.set(job.id, job.expires)
        }
        await call('ack', { id: job.id, lease: job.lease })
        wait = 1000
      } catch {
        if (stop.signal.aborted) return
        if (online || !wait) ctx.logger.warn('APAP relay or delivery unavailable, retrying')
        online = false
        wait = Math.min(60000, Math.max(5000, wait * 2))
      }
    }
  }
  ctx.on('dispose', () => stop.abort())
  void poll().catch(() => { if (!stop.signal.aborted) ctx.logger.warn('APAP notify worker stopped') })
}
