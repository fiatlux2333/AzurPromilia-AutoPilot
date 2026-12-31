import { useEffect, useRef, useState } from 'react'
import { FolderOpen, RotateCcw, Square, Volume2 } from 'lucide-react'
import { desktop, request } from './bridge'
import type { AlertSound, Commands } from './model'
import { t } from './text'
import { report, Switch, useAction } from './ui'

export default function SpecialAlertSettings() {
  const [sound, setSound] = useState<AlertSound>()
  const [preview, setPreview] = useState(false)
  const playing = useRef(false)
  const { run, busy } = useAction()

  useEffect(() => {
    if (!desktop) return
    let active = true
    void request('alertSound').then(value => { if (active) setSound(value) }).catch(report)
    return () => {
      active = false
      if (playing.current) void request('stopAlertSound').catch(report)
    }
  }, [])

  async function listen() {
    if (playing.current) return void request('stopAlertSound').catch(report)
    playing.current = true
    setPreview(true)
    try { await request('previewAlertSound') }
    catch (error) { report(error) }
    finally { playing.current = false; setPreview(false) }
  }

  const save = (patch: Commands['setAlertSound'][0]) =>
    run(async () => setSound(await request('setAlertSound', patch)))
  const disabled = busy || !sound
  const name = sound?.name ?? t('alert.default')
  return <div className="stack special-alert">
    <Switch label={t('alert.title')} help={t('alert.help')} checked={!!sound?.enabled}
      disabled={disabled} onChange={enabled => save({ enabled })} />
    {sound?.enabled && <><div className="alert-controls">
      <label className="alert-count">{t('alert.count')}
        <select value={sound?.count ?? 3} disabled={disabled} onChange={e => save({ count: Number(e.target.value) })}>
          {Array.from({ length: 10 }, (_, index) => index + 1).map(count =>
            <option key={count} value={count}>{t('alert.times', { count })}</option>)}
        </select>
      </label>
      <span className="alert-file" title={name}>{name}</span>
      <button className="button compact" disabled={disabled} onClick={listen}>
        {preview ? <Square size={15} /> : <Volume2 size={15} />}{t(preview ? 'alert.stop' : 'alert.preview')}
      </button>
      <button className="button compact" disabled={disabled || preview}
        onClick={() => run(async () => setSound(await request('chooseAlertSound')))}>
        <FolderOpen size={15} />{t('alert.choose')}
      </button>
      {sound?.name && <button className="link" disabled={disabled || preview} onClick={() => save({ reset: true })}>
        <RotateCcw size={14} />{t('alert.reset')}
      </button>}
    </div>
    <small>{t('alert.formats')}</small></>}
  </div>
}
