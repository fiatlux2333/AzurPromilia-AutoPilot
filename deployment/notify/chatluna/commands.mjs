// Other QQ adapters can use the default slash prefix. ChatLuna passes 'apap'.
export function command(content, prefix = '/apap') {
  const [head, verb = '帮助', ...args] = String(content).trim().split(/\s+/u)
  if (head.toLowerCase() !== prefix) return null
  if (verb === '绑定') {
    if (args.length !== 1 || !/^[23456789ABCDEFGHJKLMNPQRSTUVWXYZ]{8}$/iu.test(args[0])) return { op: 'usage' }
    return { op: 'bind', code: args[0].toUpperCase() }
  }
  const op = new Map([['帮助','help'], ['状态','status'], ['解绑','unbind'], ['开启','enable'], ['关闭','disable']])
  return { op: args.length ? 'help' : op.get(verb) ?? 'help' }
}

export function identity(session, groups) {
  const { platform, isDirect, selfId, guildId, channelId, userId } = session
  if (platform !== 'onebot' || isDirect || !groups.has(guildId) || guildId !== channelId ||
      selfId === userId || ![selfId, userId, guildId].every(id => /^[1-9]\d{4,19}$/u.test(id))) return null
  return { bot: selfId, group: guildId, user: userId }
}

export const replies = {
  help: 'APAP NEXT 刷闪提醒\n在软件「设置 → 通知」开启刷闪群提醒，获取绑定码后在本群发送 apap 绑定 XXXXXXXX，再回软件确认本人。\napap 状态 · apap 开启 · apap 关闭 · apap 解绑\n只提醒刷闪确认的特殊奇波。请勿使用他人的绑定码。',
  usage: '请发送 apap 绑定 加上软件显示的 8 位绑定码。',
  invalid: '绑定码无效或已过期，请回软件重新获取。',
  missing: '你还没有绑定。发送 apap 帮助 查看步骤。',
  claimed: '请回到 APAP NEXT 核对 QQ 和群号，点击「确认是我」。',
  exists: '本群已经绑定过这个 QQ。更换设备前请先发送 apap 解绑。',
  removed: '已解除本群绑定。',
  enabled: '本群接收已开启。请同时开启软件内的刷闪群提醒。',
  disabled: '本群接收已关闭。发送 apap 开启 可恢复。',
  error: '提醒服务暂时不可用，请稍后重试。'
}

export function delivery(job, groups, now) {
  if (job.state !== 'delivery' || !groups.has(job.group) || !Number.isSafeInteger(job.id) ||
      ![job.bot, job.user].every(id => typeof id === 'string' && /^[1-9]\d{4,19}$/u.test(id)) ||
      !Number.isSafeInteger(job.expires) || job.expires <= now || !Number.isSafeInteger(job.count) ||
      job.count < 1 || !['skip', 'pause'].includes(job.action)) return null
  const area = new Map([['sprout-valley','新芽山谷'], ['felis','弗利斯城邦']]).get(job.map)
  const action = job.action === 'pause' ? '暂停处理' : '绕过当前线路'
  const summary = job.count > 1 ? '共收到 ' + job.count + ' 次发现，最近一次' : ''
  return ' APAP NEXT · 刷闪发现特殊奇波！\n' + summary + (area ? area + ' · ' : '') + '遇闪策略为' + action + '。请查看发现记录。'
}
