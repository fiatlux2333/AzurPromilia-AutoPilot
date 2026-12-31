import React, { useEffect, useState } from 'react'

const status = { pending: '待审核', rejected: '已拒绝', approved: '已上架', withdrawn: '已撤回', blocked: '已封禁' }
const labels = { approved: '通过', rejected: '拒绝', withdrawn: '撤回', blocked: '封禁' }
const transitions = { pending: ['approved', 'rejected', 'blocked'], approved: ['withdrawn', 'blocked'], withdrawn: ['blocked'] }

export default function CommunityReview({ api, admin, run, busy, close }) {
  const [queue, set] = useState({ items: [] })
  const [detail, show] = useState(null)
  const [reason, explain] = useState('')
  const [error, fail] = useState('')
  async function refresh() {
    fail('')
    try {
      set(await api('/plugins/submissions'))
      show(null)
      explain('')
    } catch (e) { fail(e.message) }
  }
  useEffect(() => { refresh() }, [])
  function submit(event) {
    const file = event.target.files[0]
    event.target.value = ''
    if (!file) return
    run(async () => {
      const form = new FormData()
      form.append('file', file)
      await api('/plugins/submit', 'POST', form)
      await refresh()
    })
  }
  function review(item, state) {
    run(async () => {
      await api('/plugins/review/' + item.digest, 'POST', { state, reason })
      await refresh()
    })
  }
  return <>
    <div className="bar">
      <button className="button compact" onClick={close}>返回资源</button>
      <strong>社区插件 · {admin ? '版本审核' : '我的投稿'}</strong>
      <div className="grow"/>
      <button className="button compact" onClick={refresh} disabled={busy}>刷新</button>
      {queue.canSubmit && <label className="button primary compact">提交新版本
        <input type="file" hidden accept=".zip" disabled={busy} onChange={submit}/></label>}
    </div>
    <div className="panel adminbox community-review">
      {error || (!queue.items.length && <p>暂无投稿。通过审核的版本可在客户端插件管理页刷新目录后安装。</p>)}
      {queue.items.map(item => <section key={item.digest}>
        <div className="caption"><strong>{item.title} · {item.version}</strong> {status[item.state]}</div>
        <p>{item.id} · 投稿账号 #{item.owner} · 最低版本 {item.minHost} · {item.capabilities.join(' / ') || '无需额外权限'}</p>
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
            {detail.previous && <div>已上架版本<pre>{JSON.stringify(detail.previous, null, 2)}</pre></div>}
            <div>当前投稿<pre>{JSON.stringify(detail.current, null, 2)}</pre></div>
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
