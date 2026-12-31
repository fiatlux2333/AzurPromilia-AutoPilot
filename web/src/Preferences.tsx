import { useEffect, useRef, useState } from 'react'
import { AppWindow, Archive, BellRing, Check, Cloud as CloudIcon, FolderOpen, HardDrive, Info, Keyboard, Languages, Map, Monitor, Palette, RefreshCw, RotateCcw, Settings2 } from 'lucide-react'
import AboutPanel from './AboutPanel'
import NotificationSettings from './NotificationSettings'
import { partyIssue, patrolLimits, PatrolOptions } from './PatrolOptions'
import { receive, request, useActive, useSnapshot } from './bridge'
import { cloudDefaults } from './cloudView'
import { ThirdParty } from './Diagnostics'
import { UpdatePanel } from './UpdatePanel'
import type { Channel, CloudSettings, CombatDisplay, Commands, DeviceOptions, Settings, WindowItem } from './model'
import { t, time } from './text'
import { Blank, Caption, Dialog, Fact, Field, IconButton, notify, Numeric, report, Segments, Switch, useAction, validNumber } from './ui'
import { useWorkspace } from './workspace'
import { OcrLine } from './Readiness'
import { SessionRestore } from './Session'
import AppearancePanel, { type AppearanceProps } from './AppearancePanel'
import './preferences.css'

const tabs = [
  { key: 'device', title: t('settings.device'), icon: Monitor },
  { key: 'cloud', title: t('settings.cloud'), icon: CloudIcon },
  { key: 'keys', title: t('settings.keys'), icon: Keyboard },
  { key: 'map', title: t('settings.map'), icon: Map },
  { key: 'storage', title: t('storage.title'), icon: HardDrive },
  { key: 'notify', title: t('settings.notify'), icon: BellRing },
  { key: 'appearance', title: t('settings.appearance'), icon: Palette },
  { key: 'general', title: t('settings.general'), icon: Settings2 },
  { key: 'about', title: t('settings.about'), icon: Info },
] as const
type SectionProps = { settings: Settings; update: (fields: Partial<Settings>) => void }

function CombatDiagnostics() {
  const saved = useSnapshot()?.overlayOptions
  const { busy, run } = useAction()
  const options = saved?.combat ?? { enabled: false, regions: true, names: false, unpaired: false }
  const set = (patch: Partial<CombatDisplay>) => void run(async () => {
    receive(await request('combatOverlay', { ...options, ...patch }))
  })
  return <section className="panel panel-section stack">
    <Switch label={t('boxes.title')} help={t('boxes.help')} disabled={busy || !saved}
      checked={options.enabled} onChange={enabled => set({ enabled })} />
    {options.enabled && <>
      <div className="two">
        <Switch label={t('boxes.regions')} help={t('boxes.regionHelp')} checked={options.regions}
          disabled={busy} onChange={regions => set({ regions })} />
        <Switch label={t('boxes.names')} help={t('boxes.nameHelp')} checked={options.names}
          disabled={busy} onChange={names => set({ names })} />
      </div>
      <Switch label={t('boxes.unpaired')} help={t('boxes.unpairedHelp')} checked={options.unpaired}
        disabled={busy} onChange={unpaired => set({ unpaired })} />
      <small>{t('boxes.legend')}</small>
    </>}
  </section>
}

function Device({ settings, update }: SectionProps) {
  const [windows, setWindows] = useState<WindowItem[]>([])
  const [refresh, reload] = useState(0)
  const { busy, run } = useAction()
  const { device } = settings
  const set = (fields: Partial<DeviceOptions>) => update({ device: { ...device, ...fields } })
  useEffect(() => {
    let live = true
    request('windows').then(rows => { if (live) setWindows(rows) }, report)
    return () => { live = false }
  }, [refresh])
  return <>
    <section className="panel panel-section stack">
      <Caption>{t('settings.window')}</Caption>
      <div className="h-stack bottom">
        <Field label={t('settings.bind')} className="fill">
          <select value={device.windowId} onChange={e => {
            const windowId = Number(e.target.value)
            const match = windows.find(win => win.windowId === windowId)
            set({ windowId, processName: match?.processName ?? device.processName })
          }}>
            <option value={0}>{t('settings.autoWindow')}</option>
            {device.windowId > 0 && !windows.some(win => win.windowId === device.windowId) &&
              <option value={device.windowId}>{t('settings.oldWindow', { id: device.windowId })}</option>}
            {windows.map(win => <option key={win.windowId} value={win.windowId}>{t('settings.windowTitle', {
              title: win.title, process: win.processName, w: win.width, h: win.height,
            })}</option>)}
          </select>
        </Field>
        <IconButton label={t('settings.chooseWindow')} icon={RefreshCw} onClick={() => reload(n => n + 1)} />
      </div>
      <div className="two">
        <Field label={t('settings.process')} help={t('settings.windowHelp')}>
          <input value={device.processName} onChange={e => set({ processName: e.target.value, windowId: 0 })} />
        </Field>
        <Field label={t('settings.capture')} help={t('settings.captureHelp')}>
          <select value={device.capture} onChange={e => set({ capture: e.target.value as DeviceOptions['capture'] })}>
            {['auto', 'wgc', 'dxgi', 'gdi', 'printWindow'].map(key =>
              <option key={key} value={key}>{t('capture.' + key)}</option>)}
          </select>
        </Field>
      </div>
      <Switch label={t('settings.showPreview')} help={t('settings.previewHelp')} checked={settings.showPreview}
        onChange={showPreview => update({ showPreview })} />
      <Switch label={t('settings.maskUid')} help={t('settings.maskUidHelp')} checked={settings.maskUid}
        onChange={maskUid => update({ maskUid })} />
    </section>
    <CombatDiagnostics />
    <section className="panel panel-section stack">
      <Caption>{t('settings.cpuTitle')}</Caption>
      <Switch label={t('settings.cpuExclude')} help={t('settings.cpuExcludeHelp')} checked={settings.excludeFirstCore}
        onChange={excludeFirstCore => update({ excludeFirstCore })} />
      <Field label={t('settings.cpuPriority')} help={t('settings.cpuPriorityHelp')}>
        <select value={settings.gamePriority} onChange={e => update({ gamePriority: e.target.value as Settings['gamePriority'] })}>
          {(['original', 'idle', 'belowNormal', 'normal', 'aboveNormal', 'high'] as const).map(value =>
            <option key={value} value={value}>{t('settings.cpuLevel.' + value)}</option>)}
        </select>
      </Field>
    </section>
    <section className="panel panel-section stack">
      <Switch label={t('settings.autoElevate')} help={t('settings.elevateHelp')} checked={settings.autoElevate}
        onChange={autoElevate => update({ autoElevate })} />
      <Switch label={t('settings.autoStartGame')} help={t('settings.autoStartGameHelp')} checked={settings.autoStartGame}
        onChange={autoStartGame => update({ autoStartGame })} />
      <Switch label={t('settings.restart')} help={t('settings.restartHelp')} checked={settings.autoRestart}
        onChange={autoRestart => update({ autoRestart })} />
      <Switch label={t('settings.restartFrozenGame')} help={t('settings.restartFrozenGameHelp')} checked={settings.restartFrozenGame}
        onChange={restartFrozenGame => update({ restartFrozenGame })} />
      <div className="h-stack bottom">
        <Field label={t('settings.path')} className="fill">
          <input value={settings.gameExe} readOnly placeholder={t('settings.gamePath')} />
        </Field>
        <button className="button" disabled={busy} onClick={() => run(async () => {
          const gameExe = await request('chooseExe')
          if (gameExe) update({ gameExe })
        })}><FolderOpen size={16} />{t('settings.chooseExe')}</button>
      </div>
      <div className="h-stack bottom">
        <Field label={t('settings.launcherPath')} className="fill">
          <input value={settings.launcherExe} readOnly placeholder={t('settings.launcherPlaceholder')} />
        </Field>
        <button className="button" disabled={busy} onClick={() => run(async () => {
          const launcherExe = await request('chooseLauncher')
          if (launcherExe) update({ launcherExe })
        })}><FolderOpen size={16} />{t('settings.chooseLauncher')}</button>
      </div>
    </section>
  </>
}

function Cloud({ settings, update }: SectionProps) {
  const { home, go, settingsEdits } = useWorkspace()
  if (home?.sessionChild) return <section className="panel panel-section">{t('cloud.child')}</section>
  const cloud = { ...cloudDefaults, ...settings.cloud }
  const set = (fields: Partial<CloudSettings>) => update({ cloud: { ...cloud, ...fields } })
  return <section className="panel panel-section stack">
    <Caption>{t('settings.cloud')}</Caption>
    <Switch label={t('settings.cloudEnabled')} help={t('settings.cloudEnabledHelp')} checked={cloud.enabled}
      onChange={enabled => set({ enabled })} />
    <Field label={t('settings.cloudProfile')} help={t('settings.cloudProfileHelp')}>
      <input value={cloud.profileDirectory} placeholder={t('settings.cloudProfilePlaceholder')}
        onChange={e => set({ profileDirectory: e.target.value })} />
    </Field>
    {settingsEdits ? <small>{t('cloud.draftPending')}</small> : cloud.enabled &&
      <div><button className="button" onClick={() => go('cloud')}>{t('home.cloud.open')}</button></div>}
  </section>
}

const codeMap: Record<string, string> = {
  Space: 'Space',
  Escape: 'Escape',
  Tab: 'Tab',
  Backspace: 'Backspace',
  Enter: 'Enter',
  CapsLock: 'CapsLock',
  PageUp: 'PageUp',
  PageDown: 'PageDown',
  End: 'End',
  Home: 'Home',
  ArrowLeft: 'Left',
  ArrowUp: 'Up',
  ArrowRight: 'Right',
  ArrowDown: 'Down',
  Insert: 'Insert',
  Delete: 'Delete',
  Pause: 'Pause',
  ShiftLeft: 'Shift',
  ShiftRight: 'RShift',
  ControlLeft: 'Ctrl',
  ControlRight: 'RCtrl',
  AltLeft: 'Alt',
  AltRight: 'RAlt',
  Semicolon: ';',
  Equal: '=',
  Comma: ',',
  Minus: '-',
  Period: '.',
  Slash: '/',
  Backquote: '`',
  BracketLeft: '[',
  Backslash: '\\',
  BracketRight: ']',
  Quote: "'",
}
const modifierKeyNames = new Set(['Shift', 'RShift', 'Ctrl', 'RCtrl', 'Alt', 'RAlt'])

function captureKeyName(event: KeyboardEvent): string | undefined {
  const { code, key } = event
  if (code in codeMap) return codeMap[code]
  if (/^Key[A-Z]$/.test(code)) return code.slice(3)
  if (/^Digit[0-9]$/.test(code)) return code.slice(5)
  if (/^F([1-9]|1[0-9]|2[0-4])$/.test(code)) return code
  if (/^[a-zA-Z0-9]$/.test(key)) return key.toUpperCase()
  if (/^F([1-9]|1[0-9]|2[0-4])$/i.test(key)) return key.toUpperCase()
  return undefined
}

export function KeyCapture({ value, onChange, hotkey = false, combination = false, mouse = false }: {
  value: string; onChange: (key: string) => void; hotkey?: boolean; combination?: boolean; mouse?: boolean
}) {
  const [listening, setListening] = useState(false)
  useEffect(() => {
    if (!listening) return
    function onKeyDown(event: KeyboardEvent) {
      event.preventDefault()
      event.stopPropagation()
      if (event.repeat) return
      if ((hotkey || combination) && event.code === 'Escape') {
        setListening(false)
        return
      }
      const next = captureKeyName(event)
      if (combination && (modifierKeyNames.has(next ?? '') || event.key === 'Meta')) return
      if (!next || (hotkey && modifierKeyNames.has(next))) {
        notify(t('settings.keyUnsupported'))
        return
      }
      if (hotkey && next === 'F12') {
        notify(t('settings.stopKeyReserved'))
        return
      }
      onChange(combination ? [event.ctrlKey && 'Ctrl', event.altKey && 'Alt', event.shiftKey && 'Shift',
        event.metaKey && 'Win', next].filter(Boolean).join('+') : next)
      setListening(false)
    }
    window.addEventListener('keydown', onKeyDown, true)
    return () => window.removeEventListener('keydown', onKeyDown, true)
  }, [listening, hotkey, combination, onChange])

  return <button type="button" className={'key-capture' + (listening ? ' listening' : '')}
    aria-pressed={listening}
    onClick={() => {
      if (mouse && listening) {
        onChange('LButton')
        setListening(false)
      } else setListening(active => !active)
    }}
    onContextMenu={event => {
      if (!mouse) return
      event.preventDefault()
      if (listening) {
        onChange('RButton')
        setListening(false)
      }
    }}
    onBlur={() => setListening(false)}>
    {listening ? <span className="key-prompt"><i className="key-pulse" />{t(combination ? 'hud.shortcutPress' : hotkey ? 'settings.stopKeyCancel' : mouse ? 'settings.mousePress' : 'settings.keyPress')}</span>
      : <>
        <kbd className="key-badge">{value === 'LButton' || value === 'RButton' ? t('key.' + value) : value || t('settings.neutral')}</kbd>
        <span className="key-hint">{t('settings.keyClick')}</span>
      </>}
  </button>
}
function Keys({ settings, update }: SectionProps) {
  const { home } = useWorkspace()
  const { device, bindings } = settings
  const legacyMovement = Object.entries({ forward: 'W', backward: 'S', left: 'A', right: 'D' })
    .filter(([key, standard]) => bindings[key] && bindings[key] !== standard).map(([key]) => key)
  const groups = [
    ['base', ['interact', 'jump', 'mount', 'descend', ...legacyMovement]],
    ['combat', ['attack', 'skillE', 'skillR', 'skillQ', 'counter', 'sprint', 'combo']],
    ['interface', ['menu', 'map', 'formation', 'rewards', 'homestead']],
  ] as const
  return <>
    <section className="panel panel-section stack">
      <Caption>{t('settings.input')}</Caption>
      <p>{t('settings.inputHelp')}</p>
      <div className="three">
        {(Object.keys(device.input) as (keyof DeviceOptions['input'])[]).map(key =>
          <Field key={key} label={t('input.' + key)}>
            <select value={device.input[key]} onChange={e => update({
              device: { ...device, input: { ...device.input, [key]: e.target.value as Channel } },
            })}>
              <option value="sendInput">{t('input.sendInput')}</option>
              <option value="postMessage">{t('input.postMessage')}</option>
            </select>
          </Field>)}
        <Field label={t('settings.stop')}>
          {home?.sessionChild ? <span>{t('session.key')}</span> : <KeyCapture value={device.stopKey} hotkey onChange={stopKey => update({ device: { ...device, stopKey } })} />}
        </Field>
      </div>
    </section>
    <section className="panel panel-section stack">
      <Caption>{t('settings.binding')}</Caption>
      <p>{t('settings.keyHelp')}</p>
      {groups.map(([name, keys]) => <div className="binding-group" key={name}>
        <strong>{t('keys.' + name)}</strong>
        <div className="three">
          {keys.map(key => <Field key={key} label={t('key.' + key)}>
            <KeyCapture value={bindings[key]} mouse={key === 'attack' || key === 'counter'}
              onChange={next => update({ bindings: { ...bindings, [key]: next } })} />
          </Field>)}
        </div>
      </div>)}
    </section>
  </>
}

const limits = {
  turnPixelsPerDegree: { min: 0.1, max: 100 },
  moveMetersPerSecond: { min: 0.5, max: 100 },
  miniPixelsPerMeter: { min: 0.01, max: 100 },
  ...patrolLimits,
}
const scales = Object.keys(limits) as (keyof typeof limits)[]

function TurnStatus() {
  const value = useSnapshot()?.learnedTurn
  const active = useActive()
  const { run, busy } = useAction()
  return <div className="h-stack">
    <small className="fill">{value == null ? t('settings.turnLearning') : t('settings.turnLearned', { n: value.toFixed(2) })}</small>
    {value != null && <button className="link" disabled={active || busy}
      onClick={() => run(async () => { receive(await request('resetTurn')) })}>
      <RotateCcw size={14}/>{t('settings.turnReset')}
    </button>}
  </div>
}

function Calibration({ settings, update }: SectionProps) {
  const { home, showMapDialog, scrollToAtlas } = useWorkspace()
  const panel = useRef<HTMLElement>(null)
  useEffect(() => {
    if (!scrollToAtlas.current || !panel.current) return
    panel.current.scrollIntoView({ block: 'start' })
    scrollToAtlas.current = false
  }, [home, scrollToAtlas])
  if (!home) return null
  const { atlas } = home
  return <>
    <PatrolOptions settings={settings} update={update} />
    <section ref={panel} className="panel panel-section stack">
      <Caption side={<span className="tag">{t(atlas.hasImage ? 'atlas.loaded' : 'atlas.empty')}</span>}>
        {t('atlas.title')}
      </Caption>
      <div className="stat-grid">
        <Fact label={t('atlas.id')}>{atlas.id}</Fact>
        <Fact label={t('atlas.version')}>{atlas.version}</Fact>
        <Fact label={t('atlas.size')}>{t('unit.pixels', { width: atlas.width, height: atlas.height })}</Fact>
        <Fact label={t('atlas.ratio')}>{atlas.metersPerPixel}</Fact>
        <Fact label={t('atlas.bounds')}>{t('atlas.boundsInfo', {
          width: (atlas.width * atlas.metersPerPixel).toFixed(1), height: (atlas.height * atlas.metersPerPixel).toFixed(1),
        })}</Fact>
      </div>
      <div className="h-stack">
        <button className="button primary" onClick={() => showMapDialog('download')}>{t('atlas.download')}</button>
        <button className="button" onClick={() => showMapDialog('import')}>{t(atlas.hasImage ? 'atlas.replace' : 'atlas.import')}</button>
        <button className="button" onClick={() => showMapDialog('calibrate')}>{t('atlas.calibrate')}</button>
      </div>
    </section>
    <section className="panel panel-section stack">
      <Caption>{t('settings.mapScale')}</Caption>
      <div className="three">
        <Field label={t('settings.sensitivity')}>
          <Numeric value={settings.turnPixelsPerDegree} {...limits.turnPixelsPerDegree} onChange={turnPixelsPerDegree => update({ turnPixelsPerDegree })} />
        </Field>
        <Field label={t('settings.moveSpeed')}>
          <Numeric value={settings.moveMetersPerSecond} {...limits.moveMetersPerSecond} onChange={moveMetersPerSecond => update({ moveMetersPerSecond })} />
        </Field>
        <Field label={t('settings.miniRatio')} help={t('settings.miniRatioHelp')}>
          <Numeric value={settings.miniPixelsPerMeter} {...limits.miniPixelsPerMeter} onChange={miniPixelsPerMeter => update({ miniPixelsPerMeter })} />
        </Field>
      </div>
      <TurnStatus/>
    </section>
  </>
}
function General({ settings, update }: SectionProps) {
  const { home } = useWorkspace()
  const { run, busy } = useAction()
  return <>
    <UpdatePanel />
    <SessionRestore clean={settings.sessionClean !== false} change={sessionClean => update({ sessionClean })}
      pads={!!settings.sessionPads} changePads={sessionPads => update({ sessionPads })} />
    <section className="panel panel-section stack">
      <Caption><span className="h-stack"><Languages size={17} />{t('settings.language')}</span></Caption>
      <div className="two">
        <Field label={t('settings.ui')}><select disabled value={settings.uiLocale}>
          <option value="zh-CN">{t('settings.zhCN')}</option>
        </select></Field>
        <Field label={t('settings.game')} help={t(settings.gameLocale === 'ja-JP' ? 'jp.help' : settings.gameLocale === 'zh-TW' ? 'settings.twHelp' : 'settings.gameHelp')}>
          <select disabled={settings.gameLocale === 'ja-JP'} value={settings.gameLocale} onChange={e => update({ gameLocale: e.target.value })}>
            <option value="zh-CN">{t('settings.zhCN')}</option>
            <option value="zh-TW">{t('settings.zhTW')}</option>
            {settings.gameLocale === 'ja-JP' && <option value="ja-JP">{t('jp.language')}</option>}
          </select>
        </Field>
      </div>
      <Field label={t('settings.ocrEngine')} help={t('settings.ocrEngineHelp')}>
        <select disabled={settings.gameLocale === 'ja-JP'} value={settings.ocrEngine} onChange={e => update({ ocrEngine: e.target.value as Settings['ocrEngine'] })}>
          <option value="windows">{t('settings.ocrWindows')}</option>
          <option value="hybrid">{t('settings.ocrHybrid')}</option>
          <option value="onnx">{t('settings.ocrOnnx')}</option>
        </select>
      </Field>
      {settings.gameLocale === home?.settings.gameLocale && settings.ocrEngine === home.settings.ocrEngine && <OcrLine />}
    </section>
    <section className="panel panel-section stack">
      <Caption>{t('settings.catalog')}</Caption>
      <Field label={t('settings.catalogUrl')} help={t('settings.urlTip')}>
        <input type="url" placeholder={t('settings.urlPlaceholder')} value={settings.catalogUrl}
          onChange={e => update({ catalogUrl: e.target.value })} />
      </Field>
    </section>
    <section className="panel panel-section stack">
      <Caption side={<button className="link" disabled={busy} onClick={() => run(() => request('openData'))}>
        <FolderOpen size={15} />{t('diagnostics.openData')}
      </button>}>{t('settings.devicePath')}</Caption>
      <p className="copy">{home?.dataRoot}</p>
      <ThirdParty />
    </section>
  </>
}

const storageGroups = ['maps', 'review', 'legacy', 'shots', 'logs', 'exports', 'database', 'cache', 'webview', 'calibration', 'backups', 'other']
const toolGroups = ['eggState', 'eggImages', 'eggJaState', 'eggJaImages', 'tools', 'workshop']
const toolCategories = ['state', 'evidence', 'cache', 'unknown'] as const
const storageScopes = ['history', 'images', 'legacy', 'eggImages', 'eggJaImages', 'logs', 'exports', 'shots', 'cache'] as const

function isEggScope(key: string): key is keyof Commands['storageUsage'][1]['eggDetails'] {
  return key === 'eggImages' || key === 'eggJaImages'
}

function fileSize(bytes: number) {
  const units = ['B', 'KiB', 'MiB', 'GiB', 'TiB']
  let unit = 0
  while (bytes >= 1024 && unit < units.length - 1) {
    bytes /= 1024
    unit++
  }
  return bytes.toLocaleString('zh-CN', { maximumFractionDigits: 2 }) + ' ' + units[unit]
}

function useStorageUsage() {
  const { home } = useWorkspace()
  const [revision, setRevision] = useState(0)
  const [usage, setUsage] = useState<Commands['storageUsage'][1]>()
  const [loading, setLoading] = useState(true)
  useEffect(() => {
    let current = true
    setLoading(true)
    request('storageUsage').then(data => {
      if (current) setUsage(data)
    }).catch(() => {
      if (current) setUsage(undefined)
    }).finally(() => { if (current) setLoading(false) })
    return () => { current = false }
  }, [revision])
  const tools = (usage?.toolData ?? []).map(data => {
    const { japanese, pack, tool } = data
    const source = data.source ?? (pack ? 'workshop' : 'builtin')
    const plugin = source === 'builtin' && home?.plugins.find(p => p.id === tool)
    const name = t('storage.toolName', {
      profile: t(japanese ? 'storage.japaneseProfile' : 'storage.defaultProfile'),
      pack: source === 'builtin' ? t('storage.builtin')
        : t(source === 'community' ? 'storage.communityPack' : 'storage.workshopPack', { pack }),
      tool: plugin ? t('storage.pluginName', { name: t(plugin.nameKey), id: tool }) : tool,
    })
    const target = source === 'community' ? undefined : { japanese, source, pack, tool }
    return { key: JSON.stringify([japanese, source, pack, tool]), name, target, data }
  })
  return { usage, tools, loading, refresh: () => setRevision(n => n + 1) }
}

function StorageUsage({ usage, tools, loading, refresh, busy }: ReturnType<typeof useStorageUsage> & { busy: boolean }) {
  const { home } = useWorkspace()
  const groups = [...storageGroups, ...toolGroups]
  const total = groups.reduce((sum, key) => sum + (usage?.groups[key]?.bytes ?? 0), 0)
  function item(key: string) {
    const group = usage?.groups[key]
    const detail = isEggScope(key) ? usage?.eggDetails[key] : undefined
    const rule = !detail ? t('storage.rule.' + (key === 'eggJaState' ? 'eggState' : key))
      : detail.unavailable ? t('storage.eggUnavailable')
      : t('storage.eggDetails', { missing: detail.missing, orphan: detail.orphan })
    return <div key={key}>
      <i className={key} /><span>{t('storage.group.' + key)}</span>
      <small>{t('storage.fileCount', { count: (group?.count ?? 0).toLocaleString('zh-CN') })}</small>
      <strong>{fileSize(group?.bytes ?? 0)}</strong>
      <small className="storage-rule">{rule}</small>
    </div>
  }
  return <section className="panel panel-section stack storage-usage" aria-busy={loading}>
    <Caption side={<div className="h-stack">
      <button className="link" onClick={() => void request('openData').catch(report)} title={home?.dataRoot}>
        <FolderOpen size={15} />{t('diagnostics.openData')}
      </button>
      <IconButton icon={RefreshCw} label={t('storage.refresh')} disabled={loading || busy} onClick={refresh} />
    </div>}>{t(usage?.partial ? 'storage.partialUsage' : 'storage.usage')} {usage && <strong>{loading ? t('common.loading') : fileSize(total)}</strong>}</Caption>
    {usage ? <>
      <small>{t('storage.usageHelp')}</small>
      <div className="storage-bar" aria-hidden="true">
        {groups.map(key => <i key={key} className={key} style={{ flexGrow: usage.groups[key]?.bytes ?? 0 }} />)}
      </div>
      <div className="storage-items">{storageGroups.map(item)}</div>
      <Caption>{t('storage.toolData')}</Caption>
      <div className="storage-items">{toolGroups.map(item)}</div>
      {tools.length > 0 && <div className="storage-tools">
        <small>{t('storage.privateTools')}</small>
        {tools.map(({ key, name, data }) => <div key={key} className="storage-tool">
          <div className="h-stack">
            <strong className="fill">{name}</strong>
            <strong>{fileSize(toolCategories.reduce((sum, category) => sum + data[category], 0))}</strong>
          </div>
          <div className="storage-categories">
            {toolCategories.map(category => <Fact key={category} label={t('storage.tool.' + category)}>
              {fileSize(data[category])}
            </Fact>)}
          </div>
        </div>)}
      </div>}
      {usage.toolRuns.length > 0 && <details className="storage-runs">
        <summary>{t('storage.toolRuns')}</summary>
        <div className="stat-grid">
          {usage.toolRuns.map(({ plugin, count, oldest }) => <Fact key={plugin}
            label={t(home?.plugins.find(p => p.id === plugin)?.nameKey ?? 'task.' + plugin)}>
            {t('storage.runDetails', { count: count.toLocaleString('zh-CN'), time: new Date(oldest).toLocaleString('zh-CN') })}
          </Fact>)}
        </div>
      </details>}
      <small className="copy">{t(usage.partial ? 'storage.partial' : 'storage.current')} {home?.dataRoot}</small>
    </> : <p role="status">{t(loading ? 'common.loading' : 'storage.scanFailed')}</p>}
  </section>
}

function Storage({ settings, update }: SectionProps) {
  const active = useActive()
  const { busy, run } = useAction()
  const { busy: exporting, run: exportData } = useAction()
  const [archive, setArchive] = useState<Commands['exportStorage'][1]>(null)
  const [selection, setSelection] = useState('history')
  const [days, setDays] = useState(7)
  const [preview, setPreview] = useState<Commands['previewStorage'][1]>()
  const [confirmed, setConfirmed] = useState(false)
  const [result, setResult] = useState('')
  const storage = useStorageUsage()
  const cacheTools = storage.tools.filter(row => row.target && row.data.cacheFiles > 0)
  const selected = cacheTools.find(row => row.key === selection)
  const scope = storageScopes.find(key => key === selection) ?? 'toolCache'
  const query: Commands['previewStorage'][0] | undefined = scope === 'toolCache'
    ? selected?.target && { scope, days, ...selected.target } : { scope, days }
  const history = preview?.history
  const hasItems = history ? history.runs + history.batches + history.discoveries > 0 : !!preview?.count
  const close = () => { setPreview(undefined); setConfirmed(false) }
  const scopeName = selected ? t('storage.toolCacheName', { name: selected.name }) : t('storage.' + scope)
  const eggImages = isEggScope(scope)
  const unavailable = eggImages && storage.usage?.eggDetails[scope].unavailable
  const disabled = active || busy || exporting || unavailable || !query || ((eggImages || scope === 'toolCache') && storage.loading)
  const scopeHelp = t(eggImages ? 'storage.eggHelp' : `storage.${scope}Help`)
  const reviewImages = scope === 'images' || scope === 'legacy'
  const cutoffLabel = eggImages ? 'storage.eggBefore' : history || reviewImages ? 'storage.before' : 'storage.modifiedBefore'
  const age = days === 0 ? t('storage.allClosed') : t('storage.olderThan', { days })
  const notice = !history && preview?.unverified ? t('storage.unverified', { count: preview.unverified.toLocaleString('zh-CN') }) : ''
  async function clean() {
    if (!preview || !confirmed || disabled) return
    try {
      const done = await request('cleanStorage', { id: preview.id })
      setResult(history ? t('storage.done', { runs: history.runs, discoveries: history.discoveries })
        : t('storage.filesDone', { scope: scopeName, count: done.count, size: fileSize(done.bytes), skipped: done.skipped }) + notice)
    } finally {
      storage.refresh()
      close()
    }
  }
  return <>
    <section className="panel panel-section storage-export" aria-busy={exporting}>
      <div className="fill">
        <h2>{t('storage.exportTitle')}</h2>
        <small>{t('storage.exportHelp')}</small>
      </div>
      <button className="button" disabled={busy || exporting || !!preview} onClick={() => exportData(async () => {
        setArchive(null)
        setArchive(await request('exportStorage'))
      })}>
        <Archive size={16} />{t(exporting ? 'storage.exporting' : 'storage.exportButton')}
      </button>
      {archive && <div className="storage-result copy" role="status">
        {t('storage.exportDone', { count: archive.count.toLocaleString(), size: fileSize(archive.bytes) })} {archive.path}
        {archive.skipped > 0 && <small className="warn-ink">{t('storage.exportSkipped', { count: archive.skipped })}</small>}
        {archive.openFailed && <small className="warn-ink">{t('storage.exportOpenFailed')}</small>}
      </div>}
    </section>
    <StorageUsage {...storage} busy={busy || exporting || !!preview} />
    <section className="panel panel-section stack">
      <Caption>{t('storage.manual')}</Caption>
      <div className="two">
        <Field label={t('storage.scope')}>
          <select disabled={busy} value={selection} onChange={e => {
            const next = e.target.value
            close()
            setSelection(next)
            setDays(next === 'images' ? 1 : 7)
            setResult('')
          }}>
            {!query && <option disabled value={selection}>{t('storage.chooseScope')}</option>}
            {storageScopes.map(key => <option key={key} value={key}>{t('storage.' + key)}</option>)}
            {cacheTools.length > 0 && <optgroup label={t('storage.toolCache')}>
              {cacheTools.map(({ key, name }) => <option key={key} value={key}>{t('storage.toolCacheName', { name })}</option>)}
            </optgroup>}
          </select>
        </Field>
        <Field label={t('storage.age')}>
          <select disabled={busy || !query} value={days} onChange={e => { close(); setDays(Number(e.target.value)); setResult('') }}>
            {reviewImages && <option value={0}>{t('storage.allClosed')}</option>}
            {[1, 3, 7, 15, 30].map(n => <option key={n} value={n}>{t('storage.olderThan', { days: n })}</option>)}
          </select>
        </Field>
      </div>
      {query && <p className="storage-help">{selected && <strong>{scopeName}<br /></strong>}{scopeHelp}</p>}
      <small className={scope === 'history' || unavailable ? 'warning' : undefined}>
        {t(unavailable ? 'storage.eggUnavailable' : scope === 'history' ? 'storage.shared' : 'storage.manualFiles')}
      </small>
      <div className="h-stack">
        {query && <button className="button primary" disabled={disabled} onClick={() => run(async () => {
          setResult('')
          setPreview(await request('previewStorage', query))
        })}>{t(busy ? 'common.loading' : 'storage.preview')}</button>}
        <small className="storage-result" role="status">{result}</small>
      </div>
    </section>
    <section className="panel panel-section stack">
      <Caption>{t('storage.auto')}</Caption>
      <small>{t('storage.globalRetention')}</small>
      <Field label={t('settings.patrolRetention')} help={t(settings.gameLocale === 'ja-JP' ? 'jp.retention' : 'settings.patrolRetentionHelp')}>
        <select disabled={settings.gameLocale === 'ja-JP'} value={settings.patrolRetentionDays} onChange={e => update({ patrolRetentionDays: Number(e.target.value) })}>
          {[1, 3, 7, 15].map(days => <option key={days} value={days}>{t('settings.retentionDays', { days })}</option>)}
          <option value={0}>{t('settings.retentionNever')}</option>
        </select>
      </Field>
      <div className="storage-retention">
        <b>{t('storage.group.review')}</b><small>{t('storage.imageRetention')}</small>
        <b>{t('storage.group.logs')}</b><small>{t('storage.logRetention')}</small>
        <b>{t('storage.group.exports')}</b><small>{t('storage.exportRetention')}</small>
      </div>
    </section>
    {preview && <Dialog className="storage-preview" title={t('storage.preview')} close={close} busy={busy} focusBody footer={<>
      <button className="button" disabled={busy} onClick={close}>{t('common.cancel')}</button>
      {hasItems && <button className="button danger" disabled={disabled || !confirmed} onClick={() => run(clean)}>{t('storage.confirm')}</button>}
    </>}>
      <strong>{scopeName} · {age}</strong>
      <p>{scopeHelp}</p>
      {history && <small>{t('storage.shared')}</small>}
      {days > 0 && <p>{t(cutoffLabel, { time: time(preview.cutoff, true) })}</p>}
      <div className="stat-grid">
        {history ? (['batches', 'runs', 'defaultRuns', 'japaneseRuns', 'samples', 'moduleLogs', 'discoveries', 'reviewed'] as const)
          .map(key => <Fact key={key} label={t('storage.' + key)}>{history[key].toLocaleString('zh-CN')}</Fact>) : <>
          <Fact label={t('storage.eligible')}>{t('storage.fileCount', { count: preview.count.toLocaleString('zh-CN') })}</Fact>
          <Fact label={t('storage.reclaimable')}>{fileSize(preview.bytes)}</Fact>
        </>}
      </div>
      {notice && <p className="warning">{notice}</p>}
      {hasItems ? <>
        <p className="warning">{t(eggImages ? 'storage.eggWarning' : `storage.${scope}Warning`)}</p>
        <label className="storage-consent">
          <input type="checkbox" checked={confirmed} disabled={disabled} onChange={e => setConfirmed(e.target.checked)} />
          {history ? t('storage.consent') : t('storage.fileConsent', { scope: scopeName })}
        </label>
      </> : !notice && <p>{t('storage.empty')}</p>}
    </Dialog>}
  </>
}

export default function Preferences({ appearance }: { appearance: AppearanceProps }) {
  const { home, saveSettings, savingSettings, tab, setTab, settingsEdits, setSettingsEdits,
    leavingSettings, finishSettingsLeave } = useWorkspace()
  const draft = home && { ...home.settings, ...settingsEdits }
  const { run } = useAction()
  const [saveConsent, setSaveConsent] = useState(false)
  const active = useActive()
  const dirty = !!settingsEdits
  const update = (change: Partial<Settings>) => setSettingsEdits(current => {
    const edits = { ...current, ...change }
    for (const key of Object.keys(change) as (keyof Settings)[]) {
      if (JSON.stringify(edits[key]) === JSON.stringify(home?.settings[key])) delete edits[key]
    }
    return Object.keys(edits).length ? edits : undefined
  })
  const warnCore = !!(draft?.excludeFirstCore && !home?.settings.excludeFirstCore)
  const warnHigh = draft?.gamePriority === 'high' && home?.settings.gamePriority !== 'high'
  const warnRetention = !!(draft?.patrolRetentionDays && draft.patrolRetentionDays !== home?.settings.patrolRetentionDays)
  const invalid = draft && (!!partyIssue(draft) || scales.some(key => !validNumber(draft[key], limits[key])))
  const closePrompt = () => {
    setSaveConsent(false)
    finishSettingsLeave('cancel')
  }
  const persist = () => {
    if (!draft || active || savingSettings || invalid) return
    run(async () => {
      await saveSettings(draft, true)
      setSaveConsent(false)
      finishSettingsLeave('saved')
      notify(t('common.saved'))
    })
  }
  const Section = { device: Device, cloud: Cloud, keys: Keys, map: Calibration, storage: Storage, general: General,
    notify: null, appearance: null, about: null }[tab]
  return <div className="page preferences">
    <div className="toolbar">
      <Segments label={t('settings.tabs')} items={tabs} value={tab} onChange={setTab} />
    </div>
    {tab === 'about' ? <AboutPanel appearance={appearance.value} /> : tab === 'notify' ? <NotificationSettings /> :
      !Section ? <AppearancePanel {...appearance} /> : home && draft ? <>
      <div className="page-scroll fill stack" key={tab}>
        {active && <div className="warning">{t(tab === 'device' ? 'boxes.running' : 'settings.running')}</div>}
        <Section settings={draft} update={update} />
      </div>
      <div className="actions">
        {invalid ?
          <button className="link danger" onClick={() => setTab('map')}>{t('settings.invalidScale')}</button> :
          <small className="fill">{t(dirty ? 'settings.unsaved' : 'settings.noChanges')}</small>}
        <button className="button" disabled={savingSettings || !dirty} onClick={() => setSettingsEdits(undefined)}>
          <RotateCcw size={15} />{t('common.reset')}
        </button>
        <button className="button primary" disabled={savingSettings || active || invalid || !dirty} onClick={() => { if (warnCore || warnHigh || warnRetention) setSaveConsent(true); else persist() }}><Check size={16} />{t('settings.save')}</button>
      </div>
    </> : <div className="panel fill"><Blank icon={AppWindow}
      title={t('shell.desktopOnly')} text={t('shell.offline')} /></div>}
    {draft && (leavingSettings || saveConsent) && <Dialog
      title={t(leavingSettings ? 'settings.unsaved' : warnRetention ? 'storage.auto' : 'settings.cpuConfirm')}
      close={closePrompt} busy={savingSettings} focusBody
      footer={<>
        <button className="button" disabled={savingSettings} onClick={closePrompt}>{t('common.cancel')}</button>
        {leavingSettings && <button className="button" disabled={savingSettings}
          onClick={() => finishSettingsLeave('discard')}>{t('settings.leaveDiscard')}</button>}
        <button className="button primary" disabled={active || savingSettings || invalid}
          onClick={persist}>{t(leavingSettings ? 'settings.leaveSave' : 'settings.save')}</button>
      </>}>
      {leavingSettings && <p>{t('settings.leavePrompt')}</p>}
      {active && <p className="warning">{t('settings.running')}</p>}
      {invalid && <p className="warning">{t(partyIssue(draft) || 'settings.leaveInvalid')}</p>}
      {warnCore && <p>{t('settings.cpuWarnCore')}</p>}
      {warnRetention && <p className="warning">{t('storage.globalRetention')} {t('storage.autoWarning', { days: draft.patrolRetentionDays })}</p>}
      {warnHigh && <p>{t('settings.cpuWarnHigh')}</p>}
    </Dialog>}
  </div>
}
