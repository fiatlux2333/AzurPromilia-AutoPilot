import { useEffect, useState } from 'react'
import { BellRing, Pencil, Plus, Send, Trash2 } from 'lucide-react'
import { desktop, request } from './bridge'
import type { NotifyKind, NotifyMail, NotifyOptions, NotifyTarget } from './model'
import FarmNotificationSettings from './FarmNotificationSettings'
import SpecialAlertSettings from './SpecialAlertSettings'
import { t } from './text'
import { Blank, Caption, Dialog, Field, IconButton, notify, report, Switch, useAction } from './ui'

const kinds: NotifyKind[] = ['email', 'discord', 'weCom', 'feishu', 'serverChan', 'webhook']

const emptyMail: NotifyMail = { from: '', host: '', port: 465, startTls: false }

function mailHost(from: string) {
  const domain = from.trim().toLowerCase().split('@')[1]
  if (domain === 'foxmail.com') return 'smtp.qq.com'
  return ['qq.com', '163.com', '126.com', 'gmail.com'].includes(domain) ? 'smtp.' + domain : ''
}

function EmailFields({ draft, busy, update }: {
  draft: NotifyTarget; busy: boolean; update: (target: NotifyTarget) => void
}) {
  const mail = draft.mail ?? emptyMail
  const change = (next: Partial<NotifyMail>) => update({ ...draft, mail: { ...mail, ...next } })
  return <>
    <Field label={t('notify.mailFrom')} help={t('notify.mailFromHelp')}>
      <input type="email" autoComplete="off" spellCheck={false} disabled={busy} maxLength={254}
        value={mail.from} onChange={e => {
          const from = e.target.value
          change({ from, host: !mail.host || mail.host === mailHost(mail.from) ? mailHost(from) : mail.host })
        }} />
    </Field>
    <Field label={t('notify.mailSecret')} help={t('notify.mailSecretHelp')}>
      <input type="password" autoComplete="new-password" disabled={busy} value={draft.secret} maxLength={256}
        onChange={e => update({ ...draft, secret: e.target.value })} />
    </Field>
    <Field label={t('notify.mailTo')}>
      <input type="email" placeholder={t('notify.mailSelf')} autoComplete="off" spellCheck={false} disabled={busy}
        value={draft.address} maxLength={254} onChange={e => update({ ...draft, address: e.target.value })} />
    </Field>
    <div className="notify-mail-server">
      <Field label={t('notify.mailHost')}>
        <input value={mail.host} disabled={busy} spellCheck={false} autoComplete="off" maxLength={253}
          placeholder={t('notify.mailHostExample')} onChange={e => change({ host: e.target.value })} />
      </Field>
      <Field label={t('notify.mailSecurity')}>
        <select value={mail.startTls ? 'start' : 'tls'} disabled={busy}
          onChange={e => {
            const startTls = e.target.value === 'start'
            change({ startTls, port: [465, 587].includes(mail.port) ? (startTls ? 587 : 465) : mail.port })
          }}>
          <option value="tls">{t('notify.mailTlsMode')}</option>
          <option value="start">{t('notify.mailStartTls')}</option>
        </select>
      </Field>
      <Field label={t('notify.mailPort')}>
        <input type="number" min={1} max={65535} step={1} disabled={busy} value={mail.port || ''}
          onChange={e => change({ port: Number(e.target.value) })} />
      </Field>
    </div>
  </>
}

export default function NotificationSettings() {
  const [options, setOptions] = useState<NotifyOptions>()
  const [draft, setDraft] = useState<NotifyTarget>()
  const { run, busy } = useAction()
  useEffect(() => {
    if (!desktop) return
    let live = true
    request('notifySettings').then(value => { if (live) setOptions(value) }, report)
    return () => { live = false }
  }, [])

  const save = (next: NotifyOptions) => run(async () => {
    setOptions(await request('setNotify', next))
    setDraft(undefined)
  })
  const test = (target: NotifyTarget) => run(async () => {
    await request('testNotify', target)
    notify(t('notify.tested'))
  })
  if (!desktop) return <div className="panel fill"><Blank icon={BellRing} title={t('shell.desktopOnly')} text={t('shell.offline')} /></div>
  const targets = options?.targets ?? []
  const disabled = busy || !options
  const mail = draft?.mail
  const incomplete = draft?.kind === 'email'
    ? !mail?.from.trim() || !mail.host.trim() || !draft.secret.trim() || !Number.isInteger(mail.port) || mail.port < 1 || mail.port > 65535
    : !draft?.address.trim()
  const commit = () => {
    if (!options || !draft) return
    const known = targets.some(item => item.id === draft.id)
    void save({ ...options, targets: known ? targets.map(item => item.id === draft.id ? draft : item) : [...targets, draft] })
  }
  const on = (event: string) => !!options?.events.includes(event)
  const toggle = (event: string, blocked = false) => <Switch label={t('notify.event.' + event)} help={t('notify.eventHelp.' + event)}
    disabled={disabled || blocked} checked={on(event) && !blocked}
    onChange={next => options && save({ ...options, events: next ? [...options.events, event] : options.events.filter(item => item !== event) })} />
  return <div className="page-scroll fill stack">
    <section className="panel panel-section stack">
      <Caption>{t('notify.whenFound')}</Caption>
      <SpecialAlertSettings />
    </section>
    <FarmNotificationSettings />
    <section className="panel panel-section stack">
      <Caption side={<button className="button compact" disabled={disabled || targets.length >= 10}
        onClick={() => setDraft({ id: crypto.randomUUID(), kind: 'email', address: '', secret: '', mail: emptyMail })}>
        <Plus size={15} />{t('notify.add')}
      </button>}>{t('notify.targets')}</Caption>
      <p>{t('notify.help')}</p>
      {options && !targets.length && <small>{t('notify.empty')}</small>}
      {targets.map(target => <div className="h-stack" key={target.id}>
        <strong>{t('notify.kind.' + target.kind)}</strong>
        <small className="fill">{target.hint || t('notify.configured')}</small>
        <button className="button compact" disabled={disabled} onClick={() => test(target)}><Send size={15} />{t('notify.test')}</button>
        <IconButton icon={Pencil} label={t('common.edit')} disabled={disabled} onClick={() => setDraft(target)} />
        <IconButton icon={Trash2} label={t('common.delete')} disabled={disabled}
          onClick={() => options && save({ ...options, targets: targets.filter(item => item.id !== target.id) })} />
      </div>)}
      {toggle('special.find')}
      {toggle('patrol.report')}
      {toggle('patrol.empty', !on('patrol.report'))}
    </section>
    {draft && <Dialog title={t(targets.some(item => item.id === draft.id) ? 'notify.edit' : 'notify.add')} busy={busy}
      close={() => setDraft(undefined)} footer={<>
        <button className="button" disabled={busy || incomplete} onClick={() => test(draft)}><Send size={15} />{t('notify.test')}</button>
        <button className="button primary" disabled={busy || incomplete} onClick={commit}>{t('notify.save')}</button>
      </>}>
      <div className="stack">
        {targets.some(item => item.id === draft.id) && <small>{t(draft.kind === 'email' ? 'notify.mailReplace' : 'notify.replace')}</small>}
        <Field label={t('notify.kind')}>
          <select value={draft.kind} disabled={busy} onChange={e => setDraft({ id: draft.id, kind: e.target.value as NotifyKind, address: '', secret: '' })}>
            {kinds.map(kind => <option key={kind} value={kind}>{t('notify.kind.' + kind)}</option>)}
          </select>
        </Field>
        {draft.kind === 'email' ? <EmailFields draft={draft} busy={busy} update={setDraft} /> :
        <Field label={t(draft.kind === 'serverChan' ? 'notify.key' : 'notify.address')} help={t('notify.kindHelp.' + draft.kind)}>
          <input type="password" value={draft.address} disabled={busy} spellCheck={false} autoComplete="off"
            onChange={e => setDraft({ ...draft, address: e.target.value })} />
        </Field>}
        {draft.kind === 'feishu' && <Field label={t('notify.secret')} help={t('notify.secretHelp')}>
          <input type="password" value={draft.secret} disabled={busy} spellCheck={false} autoComplete="off"
            onChange={e => setDraft({ ...draft, secret: e.target.value })} />
        </Field>}
      </div>
    </Dialog>}
  </div>
}
