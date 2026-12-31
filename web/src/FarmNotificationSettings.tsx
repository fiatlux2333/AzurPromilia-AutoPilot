import { useEffect, useRef, useState } from 'react'
import { Copy, RefreshCw } from 'lucide-react'
import { desktop, request } from './bridge'
import type { Commands, FarmNotificationState } from './model'
import { t } from './text'
import { notify, report, Segments, Switch, useAction } from './ui'

type Edit = Commands['farmNotifications'][0]

export default function FarmNotificationSettings() {
  const [state, setState] = useState<FarmNotificationState>()
  const [url, setUrl] = useState('')
  const [secret, setSecret] = useState('')
  const [remove, setRemove] = useState(false)
  const [manage, setManage] = useState(false)
  const [issue, setIssue] = useState('')
  const [seconds, setSeconds] = useState(0)
  const seq = useRef(0)
  const { run, busy } = useAction()
  const open = state?.enabled || manage
  const polling = open && !state?.webhook && state?.state === 'waiting' && issue !== 'notify.challenge'
  const expires = Math.floor(state?.expires ?? 0)

  useEffect(() => {
    if (!expires || !open || state?.webhook) return
    function update() { setSeconds(Math.max(0, expires - Math.floor(Date.now() / 1000))) }
    update()
    const timer = window.setInterval(update, 1000)
    return () => window.clearInterval(timer)
  }, [expires, open, state?.webhook])

  useEffect(() => {
    if (!desktop) return
    const id = ++seq.current
    void request('farmNotifications', { op: 'read' }).then(data => {
      if (seq.current === id) setState(data)
    }).catch(report)
    return () => { seq.current++ }
  }, [])

  useEffect(() => {
    if (!polling || busy) return
    const id = ++seq.current
    let timer: number
    async function poll() {
      if (seq.current !== id) return
      try {
        const result = await request('farmNotifications', { op: 'status' })
        if (seq.current !== id) return
        setState(result)
        setIssue('')
        if (result.state === 'none') notify(t('farmNotify.expired'))
        if (result.state !== 'waiting') return
      } catch (err) {
        if (seq.current !== id) return
        setIssue(err instanceof Error && err.message === 'notify.challenge' ? 'notify.challenge' : 'notify.network')
        if (Date.now() >= expires * 1000 || (err instanceof Error && err.message === 'notify.challenge')) return
      }
      if (seq.current === id) timer = window.setTimeout(poll, 4000)
    }
    timer = window.setTimeout(poll, 2500)
    return () => { seq.current++; window.clearTimeout(timer) }
  }, [polling, busy, expires])

  function edit(change: Edit) {
    void run(async () => {
      seq.current++
      let result: FarmNotificationState
      try { result = await request('farmNotifications', change) }
      catch (err) {
        if (!(err instanceof Error) || err.message !== 'notify.challenge') throw err
        setIssue('notify.challenge')
        return
      }
      if (result.state === 'none' && ['confirm', 'status'].includes(change.op)) notify(t('farmNotify.expired'))
      setState(result)
      setIssue('')
      setRemove(false)
      if (result.enabled || change.op === 'toggle') setManage(false)
      if (change.op !== 'status') { setSecret(''); setUrl('') }
    })
  }
  const command = t('farmNotify.command', { code: state?.code ?? '' })
  const bound = state?.state === 'bound'
  const configured = state?.state !== 'none' || state?.host
  return <section className="panel panel-section stack farm-notify">
    <Switch label={t(state?.webhook ? 'farmNotify.legacy' : 'farmNotify.title')} help={t('farmNotify.help')} checked={!!state?.enabled}
      disabled={busy || !state} onChange={enabled => edit({ op: 'toggle', enabled })} />
    {!open && state && configured && <div className="notify-row">
      <button className="link" onClick={() => setManage(true)}>{t('farmNotify.manage')}</button>
    </div>}
    {state && open && <>
      <div className="notify-row">
        {state.host && <Segments label={t('farmNotify.channel')} value={state.webhook ? 'webhook' : 'relay'}
          items={[{ key: 'relay', title: t('farmNotify.relay'), disabled: busy },
            { key: 'webhook', title: t('farmNotify.webhook'), disabled: busy }]}
          onChange={op => edit({ op })} />}
        <small>{!state.webhook && state.endpoint ? t('farmNotify.custom', { host: state.endpoint }) :
          t(state.webhook ? 'farmNotify.hookHelp' : 'farmNotify.guide')}</small>
      </div>
      {state.webhook ? <>
        {state.host && <div className="notify-row"><strong>{state.host}</strong>
          {state.signed && <span>{t('farmNotify.signed')}</span>}
          <button className="link" disabled={busy} onClick={() => remove ? edit({ op: 'clear' }) : setRemove(true)}>
            {t(remove ? 'farmNotify.confirmClear' : 'common.remove')}</button>
          {remove && <button className="link" disabled={busy} onClick={() => setRemove(false)}>{t('common.cancel')}</button>}
        </div>}
        <div className="notify-row">
          <input type="password" autoComplete="off" aria-label={t('farmNotify.url')} placeholder={t('farmNotify.url')}
            value={url} onChange={e => setUrl(e.target.value)} maxLength={2048} />
          <input type="password" autoComplete="off" aria-label={t('farmNotify.secret')} placeholder={t('farmNotify.secret')}
            value={secret} onChange={e => setSecret(e.target.value)} maxLength={256} />
          <button className="button compact" disabled={busy || !url.trim()}
            onClick={() => edit({ op: 'save', url: url.trim(), secret })}>{t('farmNotify.save')}</button>
        </div>
      </> : state.state === 'none' ? <>
        <div className="notify-row">
          <button className="button compact" disabled={busy} onClick={() => edit({ op: 'start' })}>{t('farmNotify.start')}</button>
          {state.endpoint && <button className="link" disabled={busy}
            onClick={() => edit({ op: 'endpoint' })}>{t('farmNotify.default')}</button>}
        </div>
        <details>
          <summary>{t('farmNotify.self')}</summary>
          <div className="notify-row">
            <input type="url" autoComplete="off" aria-label={t('farmNotify.endpoint')} placeholder={t('farmNotify.endpoint')}
              value={url} onChange={e => setUrl(e.target.value)} maxLength={512} />
            <button className="button compact" disabled={busy || !url.trim()}
              onClick={() => edit({ op: 'endpoint', url: url.trim() })}>{t('farmNotify.apply')}</button>
          </div>
        </details>
      </> : <>
        <small>{t(state.state === 'waiting' ? 'farmNotify.prompt' : bound ?
          state.receiving ? 'farmNotify.bound' : 'farmNotify.off' : 'farmNotify.verify')}</small>
        <div className="notify-row">
          {state.state === 'waiting' ? <>
            <code>{command}</code>
            <button className="button compact" onClick={() => run(async () => {
              await navigator.clipboard.writeText(command)
              notify(t('farmNotify.copied'))
            })}><Copy size={14} />{t('farmNotify.copy')}</button>
            <span>{t('farmNotify.remaining', { seconds })}</span>
          </> : <strong dir="auto">{t('farmNotify.who', { nick: state.nick ?? '', user: state.user ?? '', group: state.group ?? '' })}</strong>}
          {state.state === 'claimed' && <button className="button compact" disabled={busy}
            onClick={() => edit({ op: 'confirm', challenge: state.challenge })}>{t('farmNotify.confirm')}</button>}
          <button className="button compact" disabled={busy} onClick={() => edit({ op: 'status' })}>
            <RefreshCw size={14} />{t('common.refresh')}
          </button>
          <button className="link" disabled={busy} onClick={() => bound && !remove ? setRemove(true) : edit({ op: 'unbind' })}>
            {t(bound ? remove ? 'farmNotify.remove' : 'farmNotify.unbind' : 'common.cancel')}
          </button>
          {remove && <button className="link" disabled={busy} onClick={() => setRemove(false)}>{t('common.cancel')}</button>}
        </div>
      </>}
      {issue && <small role="status">{t(issue)}</small>}
      <small>{t('farmNotify.privacy')}</small>
    </>}
  </section>
}
