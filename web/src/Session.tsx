import { useEffect, useLayoutEffect, useRef, useState } from 'react'
import { ChevronDown, CircleCheck, Monitor, Volume1, Volume2, VolumeX } from 'lucide-react'
import { currentControlEpoch, receive, request, useActive, useSnapshot } from './bridge'
import { sessionControlAction, sessionMouseHint, type GameVolume, type MouseStatus, type SessionAction, type SessionCheck, type Settings } from './model'
import { t, windowsDetail } from './text'
import { Dialog, notify, report, Switch } from './ui'
import { useWorkspace } from './workspace'

export async function copySession(text: string) {
  try { await navigator.clipboard.writeText(text); notify(t('session.copied')) }
  catch { notify(t('session.copyRetry')) }
}

function CheckStatus({ ok, experimental, systemOnly, blocked }: { ok: boolean; experimental?: boolean; systemOnly?: boolean; blocked?: boolean }) {
  if (blocked) return <span className="resource-requirement system-blocked">{t('session.unavailable')}</span>
  return ok && !experimental ? <span className="resource-pass"><CircleCheck size={14} />{t(systemOnly ? 'session.supported' : 'ready.pass')}</span> :
    <span className="resource-requirement">{t(ok ? 'session.experimental' : 'session.missing')}</span>
}

function CheckItems({ check, compact = false }: { check: SessionCheck; compact?: boolean }) {
  return <>
    {check.items.map(({ key, ok, detail, experimental, reason }) => <div key={key} className="resource-line" data-issue={!ok}>
      {!compact && <Monitor size={15} />}
      <span className="resource-name" title={detail || t('session.item.' + key)}>
        {compact && (key === 'system' || key === 'runtime') ? t('ready.' + key + 'Short') : t('session.item.' + key)}
        {detail && <small>{key === 'system' ? windowsDetail(detail) : detail}</small>}
        {!ok && reason && <small className="resource-reason">{t(reason, undefined, 'session.system.unknown')}</small>}
      </span>
      <CheckStatus ok={ok} experimental={experimental} blocked={!ok && key === 'system'} />
    </div>)}
    {check.error && <p className="warning">{t(check.error, undefined, 'session.failed')}</p>}
    {check.warning && <p className="warning">{t(check.warning)}</p>}
  </>
}

function useSessionCheck(enabled: boolean) {
  const [check, setCheck] = useState<SessionCheck | null>()
  useEffect(() => {
    if (!enabled) return
    let live = true
    setCheck(undefined)
    void request('sessionCheck').then(result => { if (live) setCheck(result) }, () => { if (live) setCheck(null) })
    return () => { live = false }
  }, [enabled])
  return { check, setCheck }
}

export function SessionResources() {
  const { home, resources } = useWorkspace()
  const check = resources.session
  const system = check?.items.find(item => item.key === 'system')
  const label = t(home?.sessionChild ? 'session.check' : 'session.optional')
  const failed = !check?.ready
  return check ? <details className="resource-group" open={failed || !!check.warning} data-issue={failed || system?.experimental}>
    <summary>
      <span className="resource-line"><Monitor size={15} />{label}<ChevronDown size={13} />
        <CheckStatus ok={!failed} experimental={system?.experimental} systemOnly={!home?.sessionChild} blocked={system?.ok === false} />
      </span>
      {system?.detail && <small>{windowsDetail(system.detail)}
        {failed && system.ok && system.experimental && <span className="warn-ink"> · {t('session.experimental')}</span>}
      </small>}
    </summary>
    <CheckItems check={check} compact />
  </details> : <div className="resource-line">
    <Monitor size={15} />{label}<small>{t(check === null ? 'ready.error' : 'ready.check')}</small>
  </div>
}

export function SessionSwitch() {
  const { home, resources, configure, starting, savingSettings, switchingMap } = useWorkspace()
  const [check, setCheck] = useState<SessionCheck>()
  const [busy, setBusy] = useState(false)
  const close = () => setCheck(undefined)
  const needsAdmin = check?.items.some(item => item.key === 'admin' && !item.ok)
  const restricted = check?.items.some(item => item.reason === 'session.locationLow')
  async function elevate() {
    setBusy(true)
    try { await request('sessionElevate') }
    catch (error) { report(error) }
    finally { setBusy(false) }
  }
  const missingClient = check?.items.some(item => (item.key === 'client' || item.key === 'launcher') && !item.ok)
  async function start(command: 'sessionSwitch' | 'sessionRepair') {
    setBusy(true)
    try {
      const result = await request(command)
      if (result === true) return
      resources.updateSession(result)
      setCheck(result.ready ? undefined : result)
    } catch (error) { report(error) }
    finally { setBusy(false) }
  }
  return <>
    <button className="button primary session-switch" disabled={!home || busy || starting || savingSettings || switchingMap}
      onClick={() => void start('sessionSwitch')}>
      {t(home?.sessionChild ? 'session.disconnect' : 'session.connect')}
    </button>
    {check && <Dialog title={t('session.check')} busy={busy} close={close} footer={<>
      <button className="button" disabled={busy} onClick={close}>{t('common.cancel')}</button>
      <button className="button" disabled={busy} onClick={() => void start('sessionSwitch')}>{t('ready.recheck')}</button>
      {restricted ? <button className="button primary" disabled={busy} onClick={() => void request('openReleases').catch(report)}>{t('session.getInstaller')}</button> :
        needsAdmin ? <button className="button primary" disabled={busy} onClick={() => void elevate()}>{t('session.elevate')}</button> :
        <button className="button primary" disabled={busy || !check.canRepair}
          onClick={() => void start('sessionRepair')}>{t('session.repair')}</button>}
    </>}>
      <div><CheckItems check={check} /></div>
      {restricted && <p>{t('session.locationHelp')} <button className="link" disabled={busy}
        onClick={() => void request('sessionPrograms').catch(report)}>{t('session.openPrograms')}</button></p>}
      <button className="link" onClick={() => void copySession([...check.items.map(i =>
        [t('session.item.' + i.key), i.detail, t(i.ok ? i.experimental ? 'session.experimental' : 'ready.pass' : 'session.missing'),
          !i.ok && i.reason ? t(i.reason) : ''].filter(Boolean).join(' · ')),
        check.error && t(check.error), check.warning && t(check.warning)].filter(Boolean).join('\n'))}>
        {t('session.copy')}</button>
      {check.items.some(i => !i.ok && i.key === 'runtime') && <p>{t('session.runtimeHint')}</p>}
      {missingClient && <p>{t('session.clientHint')} <button className="link" disabled={busy}
        onClick={() => { close(); configure('device') }}>{t('settings.device')}</button></p>}
      {check.canRepair && <p>{t('session.repairHint')}</p>}
    </Dialog>}
  </>
}

export function SessionRestore({ settings, update }: {
  settings: Settings; update: (fields: Partial<Settings>) => void
}) {
  const { home, resources, starting } = useWorkspace()
  const active = useActive()
  const { check, setCheck } = useSessionCheck(!!home && !home.sessionChild)
  const [confirm, setConfirm] = useState(false)
  const [padStatus, setPadStatus] = useState('ready.check')
  async function checkPads() {
    try { setPadStatus(await request('sessionPadStatus')) }
    catch { setPadStatus('session.padFailed') }
  }
  useEffect(() => { void checkPads() }, [])
  const [busy, setBusy] = useState(false)
  const close = () => setConfirm(false)
  async function restore() {
    setBusy(true)
    try {
      const result = await request('sessionRestore')
      resources.updateSession(result)
      setCheck(result)
      const problem = result.error || result.warning
      if (problem) report(new Error(problem))
      else notify(t('session.restored'))
      close()
    } catch (error) { report(error) }
    finally { setBusy(false) }
  }
  return <section className="panel panel-section stack">
    <strong>{t('session.check')}</strong>
    <Switch label={t('session.clean')} help={t('session.cleanHelp')} checked={settings.sessionClean !== false}
      onChange={sessionClean => update({ sessionClean })} />
    <Switch label={t('session.normalizePriority')} help={t('session.normalizePriorityHelp')} checked={settings.normalizeSessionPriority !== false}
      onChange={normalizeSessionPriority => update({ normalizeSessionPriority })} />
    <Switch label={t('session.padTitle')} help={t('session.padHelp')} checked={!!settings.sessionPads} onChange={sessionPads => update({ sessionPads })}
      disabled={!!home?.sessionChild || busy || starting} />
    <div className="h-stack">
      <small>{t(padStatus)}</small>
      <button className="button" disabled={busy} onClick={() => void checkPads()}>{t('ready.recheck')}</button>
      {!home?.sessionChild && padStatus === 'session.padDriver' && <button className="button"
        onClick={() => void request('sessionPadInstall').catch(report)}>{t('session.padInstall')}</button>}
      {!home?.sessionChild && padStatus === 'session.padRecovery' && <button className="button" disabled={busy || starting}
        onClick={() => { setBusy(true); void request('sessionPadRestore').then(checkPads).catch(report).finally(() => setBusy(false)) }}>
        {t('session.padRestore')}</button>}
    </div>
    <div className="h-stack">
      <button className="button" disabled={!check?.canRestore || active || starting || busy}
        onClick={() => setConfirm(true)}>{t('session.restore')}</button>
      <small>{t(home?.sessionChild ? 'session.restoreLocal' : check === null ? 'ready.error' : !check ? 'ready.check' :
        check.canRestore ? 'session.restoreHint' : check.warning || check.error || 'session.noBackup')}</small>
    </div>
    {confirm && <Dialog title={t('session.restore')} busy={busy} close={close} footer={<>
      <button className="button" disabled={busy} onClick={close}>{t('common.cancel')}</button>
      <button className="button primary" disabled={busy || active || starting} onClick={() => void restore()}>{t('session.restore')}</button>
    </>}><p>{t('session.restoreConfirm')}</p></Dialog>}
  </section>
}

function viewBounds(element: HTMLDivElement) {
  const { x, y, width, height } = element.getBoundingClientRect()
  const px = (value: number) => Math.round(value * window.devicePixelRatio)
  return { x: px(x), y: px(y), width: px(width), height: px(height) }
}

function SessionVolume() {
  const [value, setValue] = useState<GameVolume | null>(null)
  const [failed, setFailed] = useState(false)
  const lastAudible = useRef(50)
  const pending = useRef<GameVolume | null>(null)
  const sending = useRef(false)

  // Keep one request in flight and only the latest slider position behind it.
  async function sync(next: GameVolume | null = null) {
    if (next) {
      pending.current = next
      setValue(next)
    }
    if (sending.current) return
    sending.current = true
    try {
      do {
        const change = pending.current
        pending.current = null
        const current = await request('sessionVolume', change)
        if (current?.level) lastAudible.current = current.level
        if (change) await new Promise(resolve => setTimeout(resolve, 60))
        if (!pending.current) { setValue(current); setFailed(false) }
      } while (pending.current)
    } catch {
      pending.current = null
      setFailed(true)
      setValue(null)
    } finally { sending.current = false }
  }
  useEffect(() => {
    void sync()
    const timer = setInterval(() => { if (!document.hidden) void sync() }, 2000)
    return () => clearInterval(timer)
  }, [])

  const muted = !value || value.muted || !value.level
  const Speaker = muted ? VolumeX : value.level < 50 ? Volume1 : Volume2
  const label = t(!value ? failed ? 'audio.failed' : 'audio.wait' : muted ? 'audio.unmute' : 'audio.mute')
  return <div className="session-volume" title={label}>
    <button type="button" disabled={!value} aria-label={label} aria-pressed={!!value && muted}
      onClick={() => value && void sync({ level: value.level || lastAudible.current, muted: !muted })}>
      <Speaker size={18} />
    </button>
    <label htmlFor="game-volume">{t('audio.title')}</label>
    <output>{value ? `${value.level}%` : t(failed ? 'audio.errorShort' : 'audio.pending')}</output>
    <input id="game-volume" type="range" min={0} max={100} disabled={!value} value={value?.level ?? 0}
      onChange={event => void sync({ level: event.currentTarget.valueAsNumber, muted: event.currentTarget.valueAsNumber === 0 })} />
  </div>
}

function SessionMouse({ interactive }: { interactive: boolean }) {
  const [state, setState] = useState<MouseStatus>()
  useEffect(() => {
    if (!interactive) return
    let disposed = false, polling = false
    async function refresh() {
      if (polling || document.hidden) return
      polling = true
      try {
        const next = await request('sessionMouse')
        if (!disposed) setState(old =>
          old?.captured === next.captured && old.reason === next.reason && old.windowCursor === next.windowCursor ? old : next)
      } catch {
        if (!disposed) setState(undefined)
      } finally { polling = false }
    }
    void refresh()
    const timer = window.setInterval(refresh, 250)
    return () => {
      disposed = true
      window.clearInterval(timer)
      setState(undefined)
    }
  }, [interactive])

  const action = t(interactive ? 'session.hide' : 'session.preview')
  return <output className="session-mouse" data-captured={interactive && state?.captured && !state.reason}
    data-failed={interactive && state?.reason === 'mouse.turnFailed'}>
    {interactive && <span>{t(sessionMouseHint(state))}</span>}
    <span>{interactive && state?.reason === 'mouse.hook' ? t('session.releaseButton') :
      t('session.shortcut', { action })}</span>
  </output>
}

export function SessionWindow() {
  const { sessionLogin, starting } = useWorkspace()
  const snapshot = useSnapshot()
  const slot = useRef<HTMLDivElement>(null)
  const [scale, setScale] = useState(100)
  const bounds = useRef<ReturnType<typeof viewBounds> | undefined>(undefined)
  const [interactive, setInteractive] = useState(false)
  const [busy, setBusy] = useState(false)
  const login = useRef(sessionLogin && snapshot?.state === 'idle' && !starting)
  const hidden = useRef(false)
  const control = useRef(false)
  const pending = useRef<{ action: SessionAction } | null>(null)
  const launching = useRef(false)

  function commitControl(value: boolean) {
    control.current = value
    setInteractive(value)
  }

  useLayoutEffect(() => {
    function change(input: 'toggle' | 'release') {
      if (hidden.current) return
      const current = pending.current?.action ?? (launching.current ? 'launch' : null)
      const action = sessionControlAction(input, control.current, current, starting)
      if (action === 'released') {
        // Native hand-back already locked the viewer. Invalidate a late take
        // reply without sending another command or interrupting a launch.
        pending.current = null
        commitControl(false)
        setBusy(launching.current)
      } else if (action) void act(action)
    }
    function toggle(event: KeyboardEvent) {
      if (event.code !== 'F12' || !event.isTrusted || event.defaultPrevented || event.isComposing ||
        event.altKey || event.ctrlKey || event.shiftKey || event.metaKey || document.hidden ||
        document.querySelector('[role="dialog"],dialog[open]') || event.target instanceof HTMLElement &&
        (event.target.isContentEditable || event.target.matches('textarea,select,input:not([type=range])'))) return
      event.preventDefault()
      if (!event.repeat) change('toggle')
    }
    function release() { change('release') }
    window.addEventListener('keydown', toggle)
    window.addEventListener('apap-session-release', release)
    return () => {
      window.removeEventListener('keydown', toggle)
      window.removeEventListener('apap-session-release', release)
    }
  }, [starting])

  useLayoutEffect(() => {
    function hide() {
      hidden.current = true
      pending.current = null
      control.current = false
      bounds.current = undefined
      void request('sessionView', { x: 0, y: 0, width: 0, height: 0, interactive: false }).catch(report)
    }
    function show() {
      if (!hidden.current) return
      hidden.current = false
      commitControl(false)
      setBusy(launching.current)
    }
    hidden.current = false
    window.addEventListener('pageshow', show)
    window.addEventListener('pagehide', hide)
    if (login.current) {
      login.current = false
      void act('take')
    }
    return () => {
      window.removeEventListener('pageshow', show)
      window.removeEventListener('pagehide', hide)
      hide()
    }
  }, [])

  useLayoutEffect(() => {
    if (busy) return
    const element = slot.current!
    let timer = 0
    function update() {
      window.clearTimeout(timer)
      timer = window.setTimeout(() => {
        if (hidden.current || pending.current) return
        const next = viewBounds(element)
        const old = bounds.current
        if (old && old.x === next.x && old.y === next.y && old.width === next.width && old.height === next.height) return
        bounds.current = next
        const visible = next.width > 0 && next.height > 0
        if (!visible) commitControl(false)
        void request('sessionView', { ...next, interactive: visible && control.current }).catch(error => {
          if (bounds.current !== next) return
          bounds.current = undefined
          commitControl(false)
          report(error)
        })
      }, 100)
    }
    const observer = new ResizeObserver(update)
    observer.observe(element)
    observer.observe(element.parentElement!)
    window.addEventListener('resize', update)
    window.addEventListener('pageshow', update)
    window.addEventListener('scroll', update, true)
    return () => {
      window.clearTimeout(timer)
      observer.disconnect()
      window.removeEventListener('resize', update)
      window.removeEventListener('pageshow', update)
      window.removeEventListener('scroll', update, true)
    }
  }, [interactive, busy])

  async function act(action: SessionAction) {
    if (hidden.current || !slot.current) return
    if (action !== 'release' && (pending.current || launching.current)) return
    const command = { action }
    if (action === 'launch') launching.current = true
    else pending.current = command
    const clicked = currentControlEpoch()
    setBusy(true)
    try {
      if (action === 'launch') await request('sessionLaunch')
      else {
        const next = viewBounds(slot.current)
        bounds.current = next
        if (action === 'release') commitControl(false)
        // Only a takeover may grant control. A later layout update cannot restore it.
        await request('sessionView', action === 'take'
          ? { ...next, interactive: true, take: true }
          : { ...next, interactive: false })
        if (pending.current !== command || hidden.current || bounds.current !== next) return
        commitControl(action === 'take' && next.width > 0 && next.height > 0)
        if (action === 'resume' && slot.current && clicked === currentControlEpoch()) receive(await request('resume'))
      }
    } catch (error) {
      if (action !== 'launch') {
        if (pending.current !== command) return
        bounds.current = undefined
        commitControl(false)
      }
      report(error)
    } finally {
      if (action === 'launch') launching.current = false
      else if (pending.current === command) pending.current = null
      setBusy(launching.current || !!pending.current)
    }
  }
  return <section className="session-window">
    <div className="session-actions">
      <span className="tag good">{t(interactive ? 'session.control' : 'session.readOnly')}</span>
      <SessionVolume />
      <button className="button primary" disabled={busy || starting || interactive} onClick={() => void act('take')}>{t('session.preview')}</button>
      <button className="button" disabled={busy || !interactive} onClick={() => void act('release')}>{t('session.hide')}</button>
      <button className="button" disabled={busy || snapshot?.state !== 'paused'} onClick={() => void act('resume')}>{t('session.resume')}</button>
      <button className="button" disabled={busy || starting || !snapshot || snapshot.state === 'running' || snapshot.state === 'paused'} onClick={() => void act('launch')}>{t('session.launch')}</button>
    </div>
    <div className="session-stage"><div ref={slot} className="session-slot"
      style={{ width: `min(${scale}cqw, ${scale}cqh * 16 / 9)` }} /></div>
    <div className="session-scale"><label htmlFor="preview-scale">{t('session.scale')}</label>
      <input id="preview-scale" type="range" min={50} max={100} step={1} value={scale} disabled={busy}
        style={{ '--fill': `${(scale - 50) * 2}%` } as React.CSSProperties}
        onChange={event => setScale(event.currentTarget.valueAsNumber)} />
      <output>{scale}%</output>
      <button type="button" className="button" disabled={busy || scale === 100}
        onClick={() => setScale(100)}>{t('session.fit')}</button>
      <SessionMouse interactive={interactive} />
    </div>
    <small>{t('session.active')}</small>
  </section>
}
