import assert from 'node:assert/strict'
import {spawn} from 'node:child_process'
import {mkdtemp,rm} from 'node:fs/promises'
import {tmpdir} from 'node:os'
import {join,resolve} from 'node:path'
import {gzipSync} from 'node:zlib'
import {setTimeout as sleep} from 'node:timers/promises'
import {randomUUID} from 'node:crypto'
import {once} from 'node:events'

const root=await mkdtemp(join(tmpdir(),'pulse-smoke-'))
const base='http://127.0.0.1:'+ (process.env.PULSE_TEST_PORT||'18583')
const key=randomUUID(),dll=resolve(process.argv[2]||'Server/bin/Debug/net10.0/Server.dll')
let server
const stage=t=>console.log('PASS',t)
async function send(route,body,status=200,headers={},zip=false) {
 const res=await fetch(base+route,{headers:{Authorization:'Bearer '+key,'Content-Type':'application/json',...headers,...(zip?{'Content-Encoding':'gzip'}:{})},
 method:body?'POST':'GET',body:body?(zip?gzipSync(JSON.stringify(body)):JSON.stringify(body)):undefined})
 const raw=await res.text()
 assert.equal(res.status,status,route+' '+res.status+' '+raw.slice(0,240))
 return {data:raw?JSON.parse(raw):null,count:Number(res.headers.get('x-pulse-accepted'))}
}
async function start(){
 const env={...process.env,PULSE_DATA:root,PULSE_CLUSTER:'0',PULSE_SEED:'0',PULSE_TOKEN:key,ASPNETCORE_URLS:base}
 for(const k in env)if(k.startsWith('PULSE_WEBHOOK_'))delete env[k]
 server=spawn('dotnet',[dll],{cwd:resolve('Server'),stdio:'inherit',env,windowsHide:true})
 for(let i=0;i<200;i++){
  if(server.exitCode!=null)throw Error('Test host exited '+server.exitCode)
  if(await fetch(base+'/health').then(r=>r.ok).catch(()=>false))return
  await sleep(300)
 }
 throw Error('Startup timeout')
}
async function stop(){if(server?.exitCode===null){const ended=once(server,'exit');server.kill();await ended}}
const action=async body=>(await send('/api/action',body)).data.id
const state=async project=>(await send('/api/state?project='+project)).data.project
const project='prod'
try{
 await start()
 await send('/api/state?project=prod',null,401,{Authorization:''})
 await send('/v1/logs',{},400,{'x-pulse-project':'absent'})
 const second=await action({project,op:'org',name:'Lab'})
 const isolated=await action({project:second,op:'project',id:second,name:'QA'})
 assert.equal((await state(isolated)).name,'QA')
 stage('bearer, tenant lookup, organization and project creation')
 const ts=Date.now()-2000,timeUnixNano=String(ts)+'000000',traceId='aa'.repeat(16),spanId='bb'.repeat(8)
 const resource={attributes:[{key:'service.name',value:{stringValue:'alpha'}}]}
 const logs={resourceLogs:[{resource,scopeLogs:[{logRecords:[{timeUnixNano,severityNumber:17,severityText:'ERROR',traceId,spanId,
 body:{stringValue:'timeout token=super_secret test@example.com'},attributes:[{key:'password',value:{stringValue:'badpassword'}}]}]}]}]}
 assert.equal((await send('/v1/logs',logs,200,{},true)).count,1)
 assert.equal((await send('/v1/logs',logs)).count,0)
 const spans={resourceSpans:[{resource,scopeSpans:[{spans:[{traceId,spanId,name:'GET /cart',startTimeUnixNano:timeUnixNano,endTimeUnixNano:String(ts+80)+'000000',status:{code:2}}]}]}]}
 assert.equal((await send('/v1/traces',spans)).count,1)
 const metrics={resourceMetrics:[{resource,scopeMetrics:[{metrics:[{name:'latency',gauge:{dataPoints:[{timeUnixNano,asDouble:80}]}}]}]}]}
 assert.equal((await send('/v1/metrics',metrics)).count,1)
 const found=(await send('/api/search?project=prod&traceId='+traceId)).data
 assert.equal(found.length,2)
 assert.ok(!/super_secret|badpassword|test@example/.test(JSON.stringify(found)))
 assert.equal((await send('/api/search?project='+isolated)).data.length,0)
 assert.equal((await send('/api/aggregate?project=prod&kind=span')).data[0].p95,80)
 assert.equal((await send('/api/search?project=prod&kind=log&text=timeout')).data.length,1)
 const usage=(await send('/api/usage?project=prod')).data
 assert.equal(usage.storage.events,3)
 assert.equal(usage.intake.accepted,3)
 assert.equal(usage.intake.duplicates,1)
 assert.equal(usage.intake.queueCapacity,16)
 stage('gzip OTLP, dedup, redaction, correlation, filtering, isolation, p95 and usage')
 const service='alpha'
 await action({op:'board',name:'Latency',group:'Users',service,metric:'latency',stat:'p95'})
 await action({op:'deploy',name:'v2',service})
 const objective=await action({op:'slo',window:5,value:99,service})
 await send('/api/action',{op:'retention',window:1},400)
 await action({op:'retention',window:6})
 assert.equal((await send('/api/objectives?project=prod')).data[0].bad,1)
 await action({op:'rule',name:'slow',metric:'latency',service,value:50,route:'On-call'})
 let p
 for(let i=0;i<48;i++){p=await state(project);if(p.notices.length)break;await sleep(1000)}
 assert.equal(p.notices.length,1)
 assert.equal(p.notices[0].route,'On-call')
 assert.equal(p.incidents.length,1)
 const original=p.incidents[0].id
 async function nextState(match){
   for(let i=0;i<60;i++){
    const projectState=await state(project)
    if(match(projectState))return projectState
    await sleep(1000)
   }
   throw new Error('Policy transition did not arrive')
 }
 const burn=await action({op:'rule',id:objective,name:'Rapid burn',metric:'slo.burn',value:5,window:30})
 await send('/api/action',{op:'removeSlo',id:objective},400)
 const point=metrics.resourceMetrics[0].scopeMetrics[0].metrics[0].gauge.dataPoints[0]
 point.asDouble=0
 assert.equal((await send('/v1/metrics',metrics)).count,1)
 p=await nextState(p=>p.incidents.some(i=>i.id===original&&i.status==='Monitoring')&&p.rules.find(r=>r.id===burn)?.firing)
 const rule=p.rules.find(r=>r.id===burn)
 assert.equal(rule.shortValue,100);assert.equal(rule.longValue,100)
 assert.equal(p.incidents.length,2)
 point.asDouble=140
 assert.equal((await send('/v1/metrics',metrics)).count,1)
 p=await nextState(p=>p.incidents.some(i=>i.id===original&&i.status==='Open'))
 assert.equal(p.incidents.length,2)
 assert.equal(p.notices.filter(n=>n.incidentId===original).length,3)
 assert.equal(p.incidents.find(i=>i.id===original).timeline.length,3)
 stage('burn windows, recovery, recurrence and stable incident identity')
 await action({op:'update',id:original,status:'Resolved',owner:'SRE',note:'Recovery confirmed'})
 stage('dashboard, deployment, SLO math, retention guard, asynchronous policy, routing and incident lifecycle')
 const labs=(await send('/api/labs')).data
 assert.equal(labs.length,30)
 const c=(await send('/api/labs/1?project=prod')).data
 assert.equal(c.solution,null)
 await send('/api/diagnose',{project,id:1,hypothesis:'Insufficient evidence',evidence:[],observations:[]},400)
 assert.equal((await send('/api/labs/1?project=prod')).data.solution,null)
 stage('30 labs indexed and debrief locked without valid evidence')
 const weeks=(await send('/api/course')).data
 assert.equal(weeks.length,12)
 const tasks=weeks.flatMap(w=>w.tasks)
 assert.deepEqual(['code','interview','design'].map(k=>tasks.filter(t=>t.kind===k).length),[50,100,15])
 assert.equal(new Set(weeks.flatMap(w=>w.cases)).size,30)
 assert.ok(!JSON.stringify(weeks).includes('"solution":'))
 await action({op:'practice',id:'code-1',status:'done'})
 await action({op:'practice',id:'code-1',status:'done'})
 await send('/api/action',{op:'practice',id:'code-999',status:'done'},400)
 assert.deepEqual((await state(isolated)).practice,[])
 stage('full curriculum, valid task keys and isolated progress')
 await stop();await start()
 p=await state(project)
 assert.equal(p.boards[0].group,'Users');assert.equal(p.incidents.find(i=>i.id===original).status,'Resolved')
 assert.deepEqual(p.practice,['code-1'])
 await action({op:'practice',id:'code-1',status:'open'})
 assert.deepEqual((await state(project)).practice,[])
 assert.equal((await send('/api/search?project=prod')).data.length,5)
 stage('control and telemetry persistence after abrupt restart')
}finally{await stop();await rm(root,{recursive:true,force:true,maxRetries:5,retryDelay:300})}
