import React, { useEffect, useState } from 'react'

export default function CommunityCatalog({ api, embedded, close }) {
  const [items, setItems] = useState()
  const [error, fail] = useState('')
  useEffect(() => {
    let active = true
    api('/plugins/catalog?schema=2&workspace=chestRoute')
      .then(data => { if (active) setItems(data.packages) })
      .catch(e => { if (active) fail(e.message) })
    return () => { active = false }
  }, [api])
  return <>
    <div className="bar">
      <button className="button" onClick={close}>返回插件页</button>
      <strong>社区插件</strong>
      <span>{embedded ? '请升级 NEXT 以使用安装和更新功能。' : '在 NEXT 工坊内可直接安装和更新。也可下载 ZIP 后在插件管理中导入。'}</span>
    </div>
    <section className="panel adminbox">
      {error || (!items ? '正在读取目录…' : !items.length ? '暂无已上架的社区插件。' :
        items.map(item => <article key={item.digest} className="catalog-item">
          <div><strong>{item.title} · v{item.version}</strong>
            <p>{item.description}</p><small>{item.author} · {item.id} · 最低版本 {item.minHost}</small>
          </div>
          {!embedded && <a className="button" href={'/api/next/plugins/download/' + item.digest}
            download={item.id + '-' + item.version + '.zip'}>下载 ZIP</a>}
        </article>))}
    </section>
  </>
}
