import test from 'node:test'
import assert from 'node:assert/strict'
import { appendJobs, compile, farmPreferences, defaultFarmLoop, farmJobLoop, farmJobs, fromJob, groundDraft, playlistForExport, readChecked, readFarmLoop, row, valid } from '../src/workflowPlan.ts'
import { editorGroup, editorRoutes, routesFor } from '../src/routes.ts'
import { markForm, readFormChecks, scanStart } from '../src/map/patrolTime.ts'
import { transferRoute, editGroups, readGroups, routeSections, sortedRoutes, restoreOrder, selectRoutes, reorderRoutes } from '../src/map/routeOrder.ts'
import { parseQueue } from '../src/queueMemory.ts'
import { FIGHT_LEASH_M } from '../src/farmShinyRange.ts'
import { readFileSync } from 'node:fs'

const plan = (...rows) => ({ id: 'plan', name: 'test', rows })
const lines = [
  { id: 'a1', name: 'A1', mapId: 'sprout-valley', mapVersion: '1', revision: 'r', source: 'local', pointCount: 3, flight: true, previewOnly: false, manualStart: false, purpose: 'farm_shiny' },
  { id: 'a2', name: 'A2', mapId: 'sprout-valley', mapVersion: '1', revision: 'r', source: 'local', pointCount: 3, flight: true, previewOnly: false, manualStart: false, purpose: 'farm_shiny' },
  { id: 'b1', name: 'B1', mapId: 'felis', mapVersion: '1', revision: 'r', source: 'local', pointCount: 3, flight: true, previewOnly: false, manualStart: false, purpose: 'farm_shiny' },
  { id: 'x', name: 'preview', mapId: 'sprout-valley', mapVersion: '1', revision: 'r', source: 'local', pointCount: 3, flight: true, previewOnly: true, manualStart: false, purpose: 'farm_shiny' },
]
const farm = { lines, loop: { rounds: 3, multi: true, cooldownMin: 10 } }

test('spatial S upgrades keep the page rotation for direct runs and both workflow selections', () => {
  const spatial = { ...lines[0], spatialVersion: 1 }
  const settings = { smart: false, delay: 250, axis: ['2', 'E', 'attack'], shinyAxis: true, findAction: 'skip' }
  const loop = { ...farm.loop, settings }
  const catalog = [spatial, lines[2], { ...lines[3], mapId: 'felis', spatialVersion: 1 }]
  const direct = farmJobs(catalog, loop)
  assert.deepEqual(direct.map(j => j.farmSettings), [settings, { findAction: 'skip' }])
  for (const selection of [{ routeIds: ['a1'] }, { lines: ['a1'], rounds: 1 }]) {
    const step = { ...row('farm_shiny'), ...selection }
    const { jobs } = compile(plan(step), [], '', catalog, { lines: [spatial], loop })
    assert.deepEqual(jobs[0].farmSettings, direct[0].farmSettings)
  }
  assert.equal(farmJobs([spatial], { ...loop, settings: { ...settings, shinyAxis: false } })[0].farmSettings.shinyAxis, false)
})

test('same-kind workflow steps own their routes, map batches and timing independently of the page', () => {
  const first = { ...row('farm_shiny'), routeIds: ['b1', 'a2', 'a1'], loopSource: 'custom', rounds: 3, intervalSec: 117 }
  const second = { ...row('farm_shiny'), routeIds: ['a1'], loopSource: 'custom', rounds: 5, intervalSec: 0 }
  const third = { ...row('farm_shiny'), routeIds: ['a2'], loopSource: 'workflow', repeats: 2, gap: 15 }
  const mixed = { ...lines[1], purpose: 'farm_mixed' }
  const catalog = [lines[0], mixed, lines[2]]
  const loop = { ...farm.loop, rounds: 0, settings: { smart: true, delay: 140, findAction: 'skip' } }
  const steps = plan(first, second, third)
  const { jobs, workflow } = compile(steps, [], '', catalog, { lines: [], loop })
  assert.deepEqual(jobs.map(j => [j.lines, j.rounds, j.intervalSec]), [
    [['b1'], 3, 117], [['a2', 'a1'], 3, 117], [['a1'], 5, undefined], [['a2'], 1, undefined],
  ])
  assert.deepEqual(workflow.groups.flatMap(g => g.steps.map(s => [s.count, s.repeats, s.gap])), [[2,1,0], [1,1,0], [1,2,15]])
  assert.deepEqual(jobs[1].farmSettings, loop.settings)
  assert.deepEqual(jobs[2].farmSettings, { findAction: 'skip' })
  assert.deepEqual(compile(steps, [], '', catalog, { lines: [mixed], loop: { ...loop, rounds: 8 } }).jobs, jobs)
  const packed = playlistForExport(plan(first, second), [], catalog, [], loop)
  assert.deepEqual(packed.routes.map(s => s.id), ['b1', 'a2', 'a1'])
  assert.ok(packed.jobs.every(j => !j.farmSettings && !j.party))
})

test('workflow selection and loop can follow the farm page separately', () => {
  const own = { ...row('farm_shiny'), routeIds: ['b1'], loopSource: 'task' }
  const linked = { ...row('farm_shiny'), loopSource: 'custom', rounds: 2, intervalSec: 35 }
  const { jobs } = compile(plan(own, linked, row('farm_shiny')), [], '', lines, { lines: [lines[1]], loop: farm.loop })
  assert.deepEqual(jobs.map(j => [j.lines, j.rounds, j.intervalSec]), [[['b1'], 3, 600], [['a2'], 2, 35], [['a2'], 3, 600]])
  assert.equal(compile(plan(own), [], '', lines, { lines: [], loop: { ...farm.loop, rounds: 0 } }).jobs[0].rounds, 0)
})

test('adding a page selection saves one step across maps and never merges separate same-map batches', () => {
  const data = { plans: [plan()], selected: 'plan' }
  const batches = farmJobs([lines[2], lines[1], lines[0]], farm.loop)
  const saved = appendJobs(data, batches)
  assert.ok(valid(saved))
  assert.equal(saved.plans[0].rows.length, 1)
  assert.deepEqual(saved.plans[0].rows[0].routeIds, ['b1', 'a2', 'a1'])
  const expected = structuredClone(batches)
  batches[1].lines.reverse()
  assert.deepEqual(compile(saved.plans[0], [], '', lines, { lines: [], loop: defaultFarmLoop }).jobs, expected)
  const separate = appendJobs(data, [batches[1], batches[1]])
  assert.equal(separate.plans[0].rows.length, 2)
  assert.notEqual(separate.plans[0].rows[0].routeIds, separate.plans[0].rows[1].routeIds)
})

test('unavailable independent selections fail without substituting any checked lines', () => {
  const catalog = [...lines, { ...lines[0], id: 'p', purpose: 'patrol' }]
  for (const routeIds of [['a1', 'lost'], ['x'], ['p'], ['a1', 'a1']])
    assert.throws(() => compile(plan({ ...row('farm_shiny'), routeIds }), [], '', catalog, farm), /wf.missingRoutes/)
  assert.throws(() => compile(plan({ ...row('farm_shiny'), routeIds: [] }), [], '', catalog, farm), /wf.chooseRoutes/)
})

test('normal party slots survive workflow and queue, without changing S batches or line defaults', () => {
  const party = { pull: 2, entry: 0, main: 1 }
  const loop = readFarmLoop(JSON.stringify({ ...farm.loop, party }))
  const mixed = [{ ...lines[0], purpose: 'farm_mixed', lineParty: { pull: 0, entry: 1 } }, lines[2]]
  const jobs = farmJobs(mixed, loop)
  assert.deepEqual(jobs[0].party, party)
  assert.ok(!('party' in jobs[1]))
  assert.deepEqual(parseQueue(JSON.stringify(jobs)).jobs, jobs)
  assert.deepEqual(compile(plan(row('farm_shiny')), [], '', [], { lines: mixed, loop }).jobs, jobs)
  assert.deepEqual(mixed[0].lineParty, { pull: 0, entry: 1 })
  assert.deepEqual(readFarmLoop('{"party":{"pull":0,"entry":4,"main":0}}').party, { pull: 0 })
  assert.deepEqual(readFarmLoop('{"party":{"pull":"2","entry":2.5,"main":null}}'), defaultFarmLoop)
})

test('playlist preview lists each packed route at first use across maps and batches', () => {
  const mixed = { ...lines[1], purpose: 'farm_mixed', lineParty: { main: 1 } }
  const ground = { ...lines[0], id: 'g', flight: false, purpose: 'patrol' }
  const library = [lines[2], lines[0], ground, mixed, lines[3]]
  const checked = [mixed, lines[2], lines[0], lines[3]]
  const workflow = plan({ ...row('patrol'), route: 'g' }, row('farm_shiny'), row('daily'),
    { ...row('farm'), route: 'g', sharedFarm: true, axis: ['Q'] }, { ...row('farm_shiny'), map: 'felis' })
  const loop = { ...farm.loop, party: { main: 2 }, settings: { scan: true } }
  const exported = playlistForExport(workflow, [], library, checked, loop)
  assert.deepEqual(exported.routes, [ground, mixed, lines[0], lines[2]])
  assert.deepEqual(exported.jobs.filter(j => j.lines).map(j => j.lines), [['a2', 'a1'], ['b1'], ['b1']])
  assert.ok(exported.jobs.every(j => !('party' in j) && !('farmSettings' in j)))
  assert.deepEqual(exported.jobs.find(j => j.plugin === 'farm').axis, ['Q'])
  assert.equal(exported.jobs[1].intervalSec, 600)
  const live = compile(workflow, [], '', library, { lines: checked, loop }).jobs
  assert.deepEqual(live[1].party, { main: 2 })
  assert.deepEqual(live[1].farmSettings, { scan: true })
  assert.throws(() => playlistForExport(workflow, [], lines, checked, loop), /wf.missingRoutes/)
})

test('farm checks keep rows in place and use the patrol list order for each map', () => {
  const rows = sortedRoutes([...lines, { ...lines[0], id: 'a3', name: 'A3', purpose: 'farm_mixed' }])
  const ids = rows.map(r => r.id)
  const jobs = selected => farmJobs(selected.map(id => rows.find(r => r.id === id)), farm.loop).map(job => job.lines)
  let checked = ['b1', 'a3']
  assert.deepEqual(restoreOrder(rows, [], checked), [])
  checked = selectRoutes(rows, checked, ['a1', 'x'], true)
  assert.deepEqual(jobs(checked), [['b1'], ['a1', 'a3']])
  assert.deepEqual(rows.map(r => r.id), ids)
  const moved = reorderRoutes(rows, checked, 'sprout-valley', ['a3', 'a1'])
  assert.deepEqual(jobs(moved.checked), [['b1'], ['a3', 'a1']])
  assert.deepEqual(restoreOrder(rows, [], moved.checked), moved.order)
  const saved = sortedRoutes(rows, moved.order)
  checked = selectRoutes(saved, moved.checked, ['a3'], false)
  checked = selectRoutes(saved, checked, ['a2', 'a3'], true)
  assert.deepEqual(jobs(checked), [['b1'], ['a3', 'a2', 'a1']])
  assert.deepEqual(restoreOrder(rows, moved.order, checked), moved.order)
  assert.deepEqual(jobs(reorderRoutes(saved, checked, 'sprout-valley', ids).checked), [['b1'], ['a1', 'a2', 'a3']])
})

test('the farm batch is the checked lines of its page, one batch per map', () => {
  const jobs = farmJobs(lines, farm.loop)
  assert.deepEqual(jobs.map(job => [job.lines, job.rounds, job.intervalSec]), [[['a1', 'a2'], 3, 600], [['b1'], 3, 600]])
  assert.ok(jobs.every(job => job.plugin === 'farm_shiny' && job.routeId === ''))
  assert.deepEqual(farmJobs(lines, farm.loop, 'felis').map(job => job.lines), [['b1']])
  assert.deepEqual(farmJobs([], farm.loop), [])
})

test('zero rounds keeps one infinite multi-map batch at the end of a workflow', () => {
  const unbounded = { rounds: 0, multi: false, cooldownMin: 10 }
  assert.deepEqual(farmJobs(lines, unbounded).map(job => job.rounds), [0, 0])
  assert.deepEqual(parseQueue(JSON.stringify([{ ...farmJobs(lines, unbounded)[0], intervalSec: 600 }])).jobs,
    [{ ...farmJobs(lines, unbounded)[0], intervalSec: 600 }])
  const loop = { ...unbounded, multi: true, settings: { findAction: 'skip' } }
  const data = appendJobs({ selected: 'plan', plans: [plan(row('daily'))] }, farmJobs(lines, loop))
  assert.ok(valid(data))
  const result = compile(data.plans[0], [], '', lines, { lines: [], loop })
  assert.deepEqual(result.jobs.slice(1), farmJobs(lines, loop))
  assert.deepEqual(result.workflow.groups.map(g => g.steps[0].count), [1, 2])
  const task = row('farm_shiny')
  const run = (...rows) => compile(plan(...rows), [], '', [], { lines, loop })
  assert.equal(run(task, row('shutdown')).jobs.length, 2)
  for (const rows of [[task, row('wait')], [task, row('daily')], [task, { ...row('shutdown'), enabled: true }],
    [{ ...task, repeats: 2 }], [{ ...row('loop'), repeats: 1, body: [task] }], [{ ...row('condition'), alternate: [task] }]])
    assert.throws(() => run(...rows), /wf.farmShinyUnbounded/)
  assert.throws(() => playlistForExport(plan(task), [], lines, lines, loop), /wf.infiniteExport/)
  const workflow = compile(plan({ ...row('farm_shiny'), loopSource: 'workflow' }), [], '', [], { lines, loop: unbounded }).jobs
  assert.ok(workflow.every(job => job.rounds === 1))
})

test('the loop comes from the settings of the batch or, when the row says so, from the workflow', () => {
  assert.deepEqual(farmJobLoop(farm.loop, 'task'), { rounds: 3, intervalSec: 600 })
  assert.deepEqual(farmJobLoop({ ...farm.loop, multi: false }, 'task'), { rounds: 3, intervalSec: 0 })
  assert.deepEqual(farmJobLoop(farm.loop, 'workflow'), { rounds: 1, intervalSec: 0 })
})

test('a farm batch row in a workflow uses the settings of its page by default and the workflow when told to', () => {
  const jobs = compile(plan(row('farm_shiny')), [], '', [], farm).jobs
  assert.equal(jobs.length, 2)
  assert.ok(jobs.every(job => job.plugin === 'farm_shiny' && job.rounds === 3 && job.intervalSec === 600))
  const workflow = compile(plan({ ...row('farm_shiny'), loopSource: 'workflow' }), [], '', [], farm).jobs
  assert.ok(workflow.every(job => job.rounds === 1 && job.intervalSec === undefined))
  assert.throws(() => compile(plan(row('farm_shiny')), [], '', [], { lines: [], loop: defaultFarmLoop }), /wf.noFarmShinyLines/)
  assert.throws(() => compile(plan({ ...row('farm_shiny'), map: 'felis' }), [], '', [], { lines: lines.slice(0, 2), loop: defaultFarmLoop }), /wf.noFarmShinyLines/)
  // Only the lines of the map the row names are taken.
  assert.deepEqual(compile(plan({ ...row('farm_shiny'), map: 'felis' }), [], '', [], farm).jobs.map(job => job.lines), [['b1']])
})

test('the loop source is kept with a saved plan and a plan without it stays valid', () => {
  const saved = { ...row('loop'), body: [{ ...row('farm_shiny'), loopSource: 'workflow' }] }
  assert.ok(valid({ plans: [plan(saved)], selected: 'plan' }))
  assert.ok(valid({ plans: [plan({ ...row('farm_shiny'), loopSource: 'task' })], selected: 'plan' }))
  assert.equal(valid({ plans: [plan({ ...row('farm_shiny'), loopSource: 'elsewhere' })], selected: 'plan' }), false)
  assert.equal(fromJob({ plugin: 'farm_shiny', routeId: '', lines: ['a1'], rounds: 2, intervalSec: 600, resume: false, category: 'daily' }).loopSource, 'task')
})

test('the farm batch survives the saved queue', () => {
  const job = farmJobs(lines, farm.loop)[0]
  assert.deepEqual(parseQueue(JSON.stringify([job])).jobs, [job])
  assert.deepEqual(parseQueue(JSON.stringify([{ ...job, lines: [] }])).jobs, [])
  assert.deepEqual(parseQueue(JSON.stringify([{ ...job, intervalSec: -1 }])).jobs, [])
})

test('the settings of the batch fall back to their defaults when the stored ones are unusable', () => {
  assert.deepEqual(readFarmLoop(null), defaultFarmLoop)
  assert.deepEqual(readFarmLoop('{"rounds":-1,"multi":"yes","cooldownMin":5000}'), defaultFarmLoop)
  assert.deepEqual(readFarmLoop('{"rounds":4,"multi":true,"cooldownMin":12.5}'), { rounds: 4, multi: true, cooldownMin: 12.5 })
  // Zero rounds is unbounded and survives.
  assert.deepEqual(readFarmLoop('{"rounds":0,"multi":true,"cooldownMin":12}'), { rounds: 0, multi: true, cooldownMin: 12 })
  assert.deepEqual(readChecked('["a","a","b"]'), ['a', 'b'])
  assert.deepEqual(readChecked('{broken'), [])
  assert.deepEqual(readChecked('[1]'), [])
})

test('the station pursuit radius matches the engine', () => {
  const engine = readFileSync(new URL('../../src/Games/AzurPromilia/Farm/FarmMath.cs', import.meta.url), 'utf8')
  const leash = engine.match(/MaxLeashM = (\d+)/)
  assert.ok(leash)
  assert.equal(FIGHT_LEASH_M, Number(leash[1]))
})

test('adding multiple maps to a workflow expands the checked lines exactly once', () => {
  const data = appendJobs({ selected: 'plan', plans: [plan()] }, farmJobs(lines, farm.loop))
  assert.equal(data.plans[0].rows.length, 1)
  assert.deepEqual(compile(data.plans[0], [], '', [], farm).jobs.map(j => j.lines), [['a1', 'a2'], ['b1']])
  const job = farmJobs(lines, farm.loop)[0]
  for (const invalid of [{ rounds: -1 }, { rounds: 1.5 }, { rounds: 1000 }, { lines: ['a1', 'a1'] }])
    assert.deepEqual(parseQueue(JSON.stringify([{ ...job, ...invalid }])).jobs, [])
})

test('editor separates legacy patrol, mixed drafts and native S on the current map', () => {
  const library = [lines[0], lines[2], { ...lines[1], purpose: undefined },
    { ...lines[3], purpose: 'farm_mixed', previewReason: null }]
  assert.deepEqual(editorRoutes(library, lines[0].mapId, 'shiny').map(r => r.id), ['x','a1'])
  assert.deepEqual(editorRoutes(library, lines[0].mapId, 'patrol').map(r => r.id), ['a2'])
  assert.deepEqual(library.map(line => editorGroup(line.purpose)), ['shiny','shiny','patrol','shiny'])
})

test('a legacy ground line with stations opens in the farm editor without changing its workflow purpose', () => {
  const ground = { id: 'g', mapId: 'felis', purpose: 'patrol', farmStations: true }
  const patrol = { ...ground, id: 'p', farmStations: false }
  assert.equal(editorGroup(ground.purpose, ground.farmStations), 'shiny')
  assert.deepEqual(editorRoutes([ground, patrol], 'felis', 'shiny'), [ground])
  assert.deepEqual(editorRoutes([ground, patrol], 'felis', 'patrol'), [patrol])
  const library = [ground, patrol, lines[0], { ...lines[1], purpose: 'farm_mixed' }]
  assert.deepEqual(routesFor(library, 'patrol'), [patrol])
  assert.deepEqual(routesFor(library, 'farm_shiny').map(r => r.id), ['g','a1','a2'])
  assert.deepEqual(routesFor(library, 'farm'), [ground, patrol])
  const sourcePack = { id: 'legacy', version: '1.0.0' }
  const fixed = fromJob({ plugin: 'patrol', routeId: ground.id, sourcePack, rounds: 1, resume: false })
  const exported = playlistForExport(plan(fixed), [], library, [], defaultFarmLoop)
  assert.deepEqual(exported.routes, [ground])
  assert.deepEqual(exported.jobs[0].sourcePack, sourcePack)
  assert.equal(ground.purpose, 'patrol')
})

test('shared farm settings apply to mixed batches and linked ground steps, without exporting personal settings', () => {
  const settings = { smart: false, axis: ['E','attack'], delay: 140, rotation: { use_q: false },
    scan: false, deathRetryCount: 0, pauseOnFind: true, shinyAxis: true, minimapScore: 0 }
  const loop = readFarmLoop(JSON.stringify({ ...farm.loop, settings, party: { main: 2 } }))
  const selected = [lines[0], { ...lines[1], purpose: 'farm_mixed', lineParty: { main: 1 } }, lines[2]]
  const jobs = farmJobs(selected, loop)
  assert.deepEqual(jobs[0].farmSettings, settings)
  assert.equal(jobs[0].party, undefined)
  assert.equal(jobs[1].farmSettings, undefined)
  assert.deepEqual(parseQueue(JSON.stringify(jobs)).jobs, jobs)
  const ground = fromJob({ plugin: 'farm', routeId: 'g', rounds: 1, resume: false, farmSettings: settings })
  assert.equal(ground.sharedFarm, true)
  assert.equal(ground.farmSettings, undefined)
  const workflow = plan(ground, { ...row('farm'), route: 'g' }, row('farm_shiny'))
  assert.deepEqual(compile(workflow, [], '', [], { lines: selected, loop }).jobs.map(j => j.farmSettings),
    [settings, undefined, settings, undefined])
  assert.deepEqual(readFarmLoop('{"settings":{"axis":[],"smart":true,"delay":-1,"minimapScore":2}}'), defaultFarmLoop)
})

test('farm search and formation checks follow global preferences for mixed and S routes', () => {
  const defaults = farmPreferences(readFarmLoop('{}'))
  assert.equal(defaults.settings.fullSearch, true)
  assert.equal(defaults.settings.verifyTeam, false)
  const saved = farmPreferences(readFarmLoop('{"settings":{"fullSearch":false,"verifyTeam":true}}'))
  const selected = [{ ...lines[0], purpose: 'farm_mixed' }, lines[2]]
  const jobs = farmJobs(selected, saved)
  assert.deepEqual(jobs.map(j => [j.farmSettings.fullSearch, j.farmSettings.verifyTeam]), [[false,true],[false,true]])
  assert.deepEqual(parseQueue(JSON.stringify(jobs)).jobs, jobs)
  assert.deepEqual(compile(plan(row('farm_shiny')), [], '', [], { lines: selected, loop: saved }).jobs, jobs)
  assert.equal(farmPreferences(saved, 'axis').settings.verifyTeam, true)
  assert.equal(farmPreferences(saved, 'general').settings.fullSearch, true)
  assert.equal(farmPreferences(saved, 'general').settings.verifyTeam, false)
})

test('ignore errors is opt-in and follows mixed and legacy S jobs across maps', () => {
  assert.equal(farmPreferences(readFarmLoop('{}')).settings.ignoreErrors, false)
  assert.equal(farmPreferences(readFarmLoop('{"settings":{"ignoreErrors":"true"}}')).settings.ignoreErrors, false)
  const loop = farmPreferences(readFarmLoop('{"rounds":4,"settings":{"ignoreErrors":true}}'))
  const selected = [{ ...lines[0], purpose: 'farm_mixed' }, lines[2]]
  const jobs = farmJobs(selected, loop)
  assert.deepEqual(jobs.map(j => [j.rounds, j.farmSettings.ignoreErrors]), [[4, true], [4, true]])
  assert.deepEqual(parseQueue(JSON.stringify(jobs)).jobs, jobs)
  assert.deepEqual(compile(plan(row('farm_shiny')), [], '', [], { lines: selected, loop }).jobs, jobs)
  assert.equal(farmPreferences(loop, 'axis').settings.ignoreErrors, true)
  assert.equal(farmPreferences(loop, 'general').settings.ignoreErrors, false)
})

test('find policy follows each map, workflow and queue without changing shared routes', () => {
  const selected = [{ ...lines[0], purpose: 'farm_mixed' }, lines[2]]
  for (const findAction of ['skip', 'pause', 'off']) {
    const loop = farmPreferences(readFarmLoop(JSON.stringify({ settings: { findAction, pauseOnFind: true } })))
    const jobs = farmJobs(selected, loop)
    assert.deepEqual(jobs.map(j => j.farmSettings.findAction), [findAction, findAction])
    assert.deepEqual(jobs[1].farmSettings, { findAction })
    assert.equal('pauseOnFind' in loop.settings, false)
    assert.deepEqual(parseQueue(JSON.stringify(jobs)).jobs, jobs)
    assert.deepEqual(compile(plan(row('farm_shiny')), [], '', [], { lines: selected, loop }).jobs, jobs)
    assert.ok(playlistForExport(plan(row('farm_shiny')), [], selected, selected, loop).jobs.every(j => !j.farmSettings))
  }
  for (const settings of [{ pauseOnFind: true }, { pauseOnFind: false }, { findAction: 'bad' }])
    assert.equal(farmPreferences(readFarmLoop(JSON.stringify({ settings }))).settings.findAction, settings.pauseOnFind === true ? 'pause' : 'skip')
})

test('ground defaults preserve authored rounds until explicitly overridden', () => {
  const defaults = { ...row('farm'), rounds: 3 }
  const preset = { smart: false, axis: ['R'], delay: 300, rounds: 5, deathRetryCount: 2 }
  assert.equal(groundDraft(defaults, preset).rounds, 5)
  assert.equal(groundDraft({ ...defaults, overrideRounds: true }, preset).rounds, 3)
  assert.equal(groundDraft(defaults, preset).deathRetryCount, 2)
  assert.equal(preset.rounds, 5)
})

test('farm settings migrate slots and reset skill and combat preferences independently', () => {
  const loop = farmPreferences({ ...defaultFarmLoop, party: { pull: 0, entry: 3, main: 2 } })
  assert.equal(loop.settings.rotation.smart_mash_main_char, 2)
  assert.equal(loop.settings.rotation.ranged_pull_char, 0)
  assert.equal(loop.settings.findAction, 'skip')
  assert.equal(loop.settings.bossVisit, 'dailyVisit')
  assert.equal(loop.settings.requireWorld, true)
  assert.equal(loop.settings.deathRetryCount, 0)
  loop.settings.findAction = 'pause'
  assert.equal(farmPreferences(readFarmLoop(JSON.stringify(loop))).settings.findAction, 'pause')
  assert.equal(farmPreferences(loop, 'general').settings.findAction, 'skip')
  loop.settings.shinyAxis = true
  loop.settings.scan = true
  const fresh = farmPreferences(loop, 'axis').settings
  assert.equal(fresh.scan, undefined)
  assert.equal(fresh.findAction, 'pause')
  assert.equal(fresh.shinyAxis, false)
  assert.deepEqual(fresh.rotation, farmPreferences(defaultFarmLoop).settings.rotation)
  assert.deepEqual(fresh.rotation.smart_mash_chars, [1])
  assert.equal(fresh.rotation.smart_mash_main_char, 1)
  assert.equal(fresh.rotation.ranged_pull_char, 1)
  assert.equal(fresh.rotation.ranged_pull_next_char, 1)
  assert.equal(fresh.rotation.smart_mash_main_s, 18)
  assert.equal(fresh.rotation.smart_mash_sub_s, 5)
  assert.equal(fresh.rotation.low_hp_switch, false)
  assert.equal(fresh.rotation.auto_f_break, true)
  assert.equal(fresh.rotation.auto_ult_switch, false)
  assert.equal(fresh.smart, true)
  assert.equal(fresh.delay, 140)
  assert.equal(fresh.rotation.ring_action, 'guard')
  const legacy = { ...loop, settings: { ...fresh, rotation: { dodge_ring: true } } }
  const updated = farmPreferences(legacy)
  assert.equal(updated.settings.rotation.ring_action, 'dodge')
  assert.equal('dodge_ring' in updated.settings.rotation, false)
  updated.settings.rotation.ring_action = 'guard'
  const guarded = farmPreferences(readFarmLoop(JSON.stringify(updated)))
  assert.equal(guarded.settings.rotation.ring_action, 'guard')
  assert.equal(farmPreferences(guarded, 'axis').settings.rotation.ring_action, 'guard')
  const reset = farmPreferences(loop, 'general')
  assert.equal(reset.settings.rotation.ranged_pull_char, 0)
  assert.equal(reset.settings.shinyAxis, true)
  assert.equal(reset.settings.scan, undefined)
  assert.equal(reset.settings.rotation.smart_mash_main_char, 2)
  assert.deepEqual(farmPreferences(readFarmLoop(JSON.stringify(reset))).settings.rotation, reset.settings.rotation)
})

test('skill recovery is shared by both axes and resets independently of encounter settings', () => {
  const loop = farmPreferences(defaultFarmLoop)
  assert.deepEqual(loop.settings.rotation.skill_cooldowns, { 1: { e: 2, r: 5 }, 2: { e: 2, r: 5 }, 3: { e: 2, r: 5 } })
  assert.equal(loop.settings.findAction, 'skip')
  assert.equal(loop.settings.patrolLanding, true)
  assert.equal(loop.settings.minimapScore, 0)
  assert.deepEqual(farmJobLoop(loop, 'task'), { rounds: 1, intervalSec: 0 })
  loop.settings.rotation.skill_cooldowns[2] = { q: 5, e: 0, r: 1.7 }
  loop.settings.rotation.low_hp_switch = true
  loop.settings.smart = false
  const saved = farmPreferences(readFarmLoop(JSON.stringify(loop)))
  assert.deepEqual(saved.settings.rotation.skill_cooldowns[2], { e: 0, r: 1.7 })
  assert.equal(saved.settings.rotation.low_hp_switch, true)
  assert.deepEqual(farmPreferences(saved, 'general').settings.rotation, saved.settings.rotation)
  assert.deepEqual(farmPreferences(saved, 'axis').settings.rotation.skill_cooldowns[2], { e: 2, r: 5 })
  saved.settings.smart = true
  const mixed = [{ ...lines[0], purpose: 'farm_mixed' }]
  assert.deepEqual(farmJobs(mixed, saved)[0].farmSettings.rotation.skill_cooldowns[2], { e: 0, r: 1.7 })
  assert.deepEqual(farmJobs(lines, saved)[0].farmSettings, { findAction: 'skip' })
})

test('partial saved profiles fill missing slot defaults and keep explicit disabled switches', () => {
  const saved = { smart: true, delay: 140, rotation: { smart_mash_main_char: 2, ranged_pull_char: 0 } }
  const { rotation } = farmPreferences({ ...defaultFarmLoop, settings: saved }).settings
  assert.deepEqual(rotation.smart_mash_chars, [2])
  assert.equal(rotation.smart_mash_sub_s, 5)
  assert.equal(rotation.ranged_pull_char, 0)
  assert.equal(rotation.ranged_pull_next_char, 1)
})

test('farm groups move members on one map and release routes when dissolved', () => {
  const mapId = 'sprout-valley'
  const first = { mapId, name: 'A', ids: ['a2', 'a1'] }
  const other = { mapId: 'felis', name: 'A', ids: ['b1'] }
  const saved = readGroups([first, other, null, { ids: 'invalid' }])
  const next = editGroups(saved, mapId, '', { mapId, name: 'B', ids: ['a1'] })
  assert.deepEqual(next[0].ids, ['a2'])
  assert.deepEqual(next[1], other)
  const renamed = editGroups(next, mapId, 'B', { mapId, name: 'C', ids: ['a1'] })
  const released = editGroups(renamed, mapId, 'A')
  assert.deepEqual(released.map(group => group.name), ['A', 'C'])
  const parts = routeSections(lines.slice(0, 2), released.filter(group => group.mapId === mapId))
  assert.deepEqual(parts.map(g => [g.name, g.rows.map(row => row.id)]), [['C', ['a1']], ['', ['a2']]])
  assert.deepEqual(routeSections(lines.slice(0, 2), [first])[0].rows, lines.slice(0, 2))
})

test('25 manual slots share one game day across maps and reset at Beijing 04:00', () => {
  const before = scanStart(Date.parse('2026-12-28T03:59:59.999+08:00'))
  const after = scanStart(Date.parse('2026-12-28T04:00:00.000+08:00'))
  let state = readFormChecks({ day: before, slots: [0, 0, 25, -1, '2'] }, before)
  assert.deepEqual(state.slots, [0])
  for (let slot = 0; slot < 25; slot++) state = markForm(state, before, slot, true)
  assert.equal(state.slots.length, 25)
  assert.equal(markForm(state, before, 24, false).slots.length, 24)
  assert.deepEqual(readFormChecks(state, after).slots, [])
  assert.deepEqual(markForm(state, after, 5, true), { day: after, slots: [5] })
})

test('dragging a line moves membership, preserves cross-map slots and respects an insertion anchor', () => {
  const mapId = 'sprout-valley'
  const c = { ...lines[0], id: 'a3' }
  const rows = [lines[0], lines[2], lines[1], c]
  const checked = ['a1', 'b1', 'a2']
  const groups = [{ mapId, name: 'first', ids: ['a1'] }, { mapId, name: 'next', ids: ['a2', 'a3'] },
    { mapId: 'felis', name: 'first', ids: ['b1'] }]
  const result = transferRoute(rows, checked, groups, mapId, 'a1', 'next', 'a2', true)
  assert.deepEqual(result.order, ['a2', 'b1', 'a1', 'a3'])
  assert.deepEqual(result.checked, ['a2', 'b1', 'a1'])
  assert.deepEqual(result.groups.map(g => g.ids), [[], ['a2', 'a3', 'a1'], ['b1']])
  const before = transferRoute(rows, checked, groups, mapId, 'a1', 'next', 'a3')
  assert.deepEqual(before.order, result.order)
  const empty = transferRoute(rows, checked, result.groups, mapId, 'a3', 'first')
  assert.deepEqual(empty.groups[0].ids, ['a3'])
  assert.deepEqual(empty.checked, checked)
  const other = transferRoute(rows, checked, groups, mapId, 'a1', '')
  assert.deepEqual(other.order, ['a2', 'b1', 'a3', 'a1'])
  assert.deepEqual(other.groups[0].ids, [])
  assert.equal(transferRoute(rows, checked, groups, mapId, 'a1', 'deleted'), undefined)
  assert.equal(transferRoute(rows, checked, groups, mapId, 'a1', 'next', 'b1'), undefined)
})
