import React, { useEffect, useState } from 'react'

const labelsByKey = COMMUNITY_LABELS
function permissions(caps) {
  const workflow = caps.includes('workflow.add')
  return caps.map(cap => {
    const label = (workflow && labelsByKey['community.planAccess.' + cap]) || labelsByKey['community.' + cap]
    return label ? `${label} (${cap})` : cap
  }).join(' / ') || labelsByKey['community.noAccess']
}

function ReviewVersion({ title, version }) {
  const plans = version.plugin.plans ?? []
  return <div>
    <strong>{title}</strong>
    {plans.length > 0 && <div>
      <p>{permissions(['workflow.add'])} · {plans.length}</p>
      <ol>{plans.map(({ id, label, op, ...params }) => <li key={id}>
        <bdi>{label}</bdi> · <code>{id}</code> · <code>{op}</code>
        {params.revisit && <> · {permissions(['home.revisit'])}</>}
        {Object.keys(params).length > 0 && <pre>{JSON.stringify(params, null, 2)}</pre>}
      </li>)}</ol>
    </div>}
    <pre>{JSON.stringify(version, null, 2)}</pre>
  </div>
}

const status = { pending: '待审核', rejected: '已拒绝', approved: '已上架', withdrawn: '已撤回', blocked: '已封禁' }
const labels = { approved: '通过', rejected: '拒绝', withdrawn: '撤回', blocked: '封禁' }
const transitions = { pending: ['approved', 'rejected', 'blocked'], approved: ['withdrawn', 'blocked'], withdrawn: ['blocked'] }

export function CommunityUpload({ api, host, nativePicker, run, busy, close, submitted }) {
  const [file, select] = useState(null)
  const [error, fail] = useState('')
  const [picking, setPicking] = useState('')
  function choose(zip) {
    const invalid = zip && (!/\.zip$/i.test(zip.name) || !zip.size || zip.size > 512 * 1024)
    select(invalid ? null : zip)
    fail(invalid ? labelsByKey['community.archive'] : '')
  }
  useEffect(() => {
    if (!picking) return
    function failed(key) {
      select(null)
      fail(labelsByKey[key] || labelsByKey['hub.pluginReadError'])
      setPicking('')
    }
    function receive({ data }) {
      if (data?.type !== 'pluginPicked' || data.id !== picking) return
      setPicking('')
      if (data.error) return failed(data.error)
      if (!data.name) return
      try {
        const bytes = Uint8Array.from(atob(data.data), c => c.charCodeAt(0))
        choose(new File([bytes], data.name, { type: 'application/zip' }))
      } catch { failed() }
    }
    host.addEventListener('message', receive)
    try { host.postMessage({ type: 'choosePlugin', id: picking }) }
    catch { failed() }
    return () => host.removeEventListener('message', receive)
  }, [host, picking])
  function submit() {
    run(async () => {
      fail('')
      const form = new FormData()
      form.append('file', file)
      try {
        const { state } = await api('/plugins/submit', 'POST', form)
        submitted(status[state])
      } catch (e) {
        fail(e.message.replace(/^community\.\w+/, key => labelsByKey[key] || key))
      }
    })
  }
  return <>
    <p>{labelsByKey['hub.pluginHint']}</p>
    {nativePicker ? <div className="plugin-picker">
      <span>{labelsByKey['hub.pluginZip']}</span>
      <div className="line">
        <button className="button" type="button" autoFocus disabled={busy || !!picking}
          onClick={() => { fail(''); setPicking(crypto.randomUUID()) }}>
          {labelsByKey[picking ? 'hub.pluginChoosing' : 'hub.pluginChoose']}
        </button>
        <bdi aria-live="polite">{file?.name || labelsByKey['hub.pluginEmpty']}</bdi>
      </div>
    </div> : <label>{labelsByKey['hub.pluginZip']}
      <input type="file" autoFocus accept=".zip" disabled={busy} onChange={e => choose(e.target.files[0])} />
      {host && <small>{labelsByKey['hub.pluginLegacy']}</small>}
    </label>}
    <small>{labelsByKey['hub.pluginFiles']}</small>
    {error && <p role="alert" className="danger">{error}</p>}
    <div className="line">
      <div className="grow" />
      <button className="button" disabled={busy} onClick={close}>{labelsByKey['common.cancel']}</button>
      <button className="button primary" disabled={busy || !!picking || !file} onClick={submit}>
        {labelsByKey[busy ? 'hub.pluginSubmitting' : 'hub.pluginSubmit']}
      </button>
    </div>
  </>
}

export default function CommunityReview({ api, admin, run, busy, close }) {
  const [queue, set] = useState({ items: [], page: 1 })
  const [detail, show] = useState(null)
  const [reason, explain] = useState('')
  const [error, fail] = useState('')
  async function refresh(page = 1) {
    fail('')
    try {
      set({ ...await api('/plugins/submissions?page=' + page), page })
      show(null)
      explain('')
    } catch (e) { fail(e.message) }
  }
  useEffect(() => { refresh() }, [])
  function review(item, state) {
    run(async () => {
      await api('/plugins/review/' + item.digest, 'POST', { state, reason })
      await refresh(queue.page)
    })
  }
  return <>
    <div className="bar">
      <button className="button compact" onClick={close}>返回资源</button>
      <strong>社区插件 · {admin ? '版本审核' : '我的投稿'}</strong>
      <div className="grow"/>
      <button className="button compact" onClick={() => run(() => refresh())} disabled={busy}>刷新</button>
    </div>
    <div className="panel adminbox community-review">
      <p>{admin ? '待审核的版本排在前面。先核对投稿账号、权限和版本内容，再决定是否上架。' :
        '提交插件 ZIP 后等待管理员审核。每个版本单独审核，新版本通过前，已上架版本仍可下载。'}</p>
      {(queue.page > 1 || queue.hasMore) && <div className="h-stack">
        <button className="button compact" disabled={busy || queue.page === 1}
          onClick={() => run(() => refresh(queue.page - 1))}>{labelsByKey['wf.prevPage']}</button>
        <span>{queue.page}</span>
        <button className="button compact" disabled={busy || !queue.hasMore}
          onClick={() => run(() => refresh(queue.page + 1))}>{labelsByKey['wf.nextPage']}</button>
      </div>}
      {error || (!queue.items.length && <p>暂无投稿。通过审核的版本可在新版 NEXT 的创意工坊中安装和更新。</p>)}
      {queue.items.map(item => <section key={item.digest}>
        <div className="caption"><strong>{item.title} · {item.version}</strong> · schema v{item.schemaVersion ?? 1} · {status[item.state]}</div>
        <p>{item.id} · 投稿账号 {item.ownerName} #{item.owner} · 包内署名 {item.author} · 最低版本 {item.minHost} · {permissions(item.capabilities)}</p>
        <p>{item.description}</p>
        <small>{item.digest}</small>
        {item.reason && <p>审核意见 · {item.reason}</p>}
        {admin && <button className="button compact" disabled={busy} onClick={() => run(async () => {
          const data = await api('/plugins/inspect/' + item.digest)
          show({ ...data, digest: item.digest })
          explain('')
        })}>核对版本</button>}
        {admin && detail?.digest === item.digest && <>
          <div className="review-columns">
            {detail.previous && <ReviewVersion title="已上架版本" version={detail.previous}/>}
            <ReviewVersion title="当前投稿" version={detail.current}/>
          </div>
          {transitions[item.state] && <div className="h-stack">
            <input placeholder="审核意见，拒绝、撤回或封禁时必填" maxLength={500} value={reason} onChange={e => explain(e.target.value)}/>
            {transitions[item.state].map(s => <button className="button compact" key={s}
              disabled={busy || (s !== 'approved' && !reason.trim())} onClick={() => review(item, s)}>{labels[s]}</button>)}
          </div>}
        </>}
      </section>)}
    </div>
  </>
}
