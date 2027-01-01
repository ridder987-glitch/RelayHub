/* Start a fresh --headless loopback server for 110 seconds, then run
   node tests/groups120.cjs PORT --expiry  (omit --expiry for a short run). */
const assert=require('node:assert/strict')
const {setTimeout:wait}=require('node:timers/promises')
const port=Number(process.argv[2])
assert(Number.isInteger(port)&&port>1024&&port<=65535)
const url='http://127.0.0.1:'+port+'/v2/rooms'
const tag={game:'demo120',version:13}
const opts={...tag,name:'Room',capacity:8}
const snap={zone:7,wave_2:-6,small:-2147483648,abcdefghijkl:2147483647}
async function req(path,body,member,status=200){
  const headers={'Content-Type':'application/json'}
  if(member)headers.Authorization='Bearer '+member.token
  const res=await fetch(url+path,{method:body==null?'GET':'POST',headers,signal:AbortSignal.timeout(5000),
    body:body==null||Buffer.isBuffer(body)||typeof body==='string'?body:JSON.stringify(body)})
  assert.equal(res.status,status,path)
  return res.headers.get('content-type')?.startsWith('application/octet-stream')?
    Buffer.from(await res.arrayBuffer()):res.json()
}
const endpoint=(p,op)=>'/'+p.id+'/'+op
const list=async (details=true,version=tag.version)=>
  (await req('?game='+tag.game+'&version='+version+(details?'&details=1':''))).rooms
const create=(info={})=>req('',{...opts,...info})
const join=(p,status=200)=>req(endpoint(p,'join'),{...tag,code:p.code},null,status)
const sync=(p,data=[])=>req(endpoint(p,'sync'),Buffer.from(data),p)
const leave=p=>req(endpoint(p,'leave'),'',p)
const resume=(p,status=200)=>req(endpoint(p,'resume'),'',p,status)
const update=(p,fields,status=200)=>req(endpoint(p,'fields'),{fields},p,status)
const check=(p,n)=>async result=>assert.deepEqual(result,{ok:true,slot:p.slot,capacity:p.capacity,players:n})

async function recovery(){
  const h=await create({fields:snap})
  const row={id:h.id,name:opts.name,players:1,capacity:h.capacity}
  assert.deepEqual(await list(false),[row])
  assert.deepEqual(await list(),[{...row,fields:snap}])
  assert.deepEqual(await list(true,14),[])
  const members=[h,...await Promise.all(Array.from({length:7},()=>join(h)))]
  await join(h,409)
  assert.deepEqual(await list(false),[])
  assert.deepEqual(await list(),[{...row,players:8,fields:snap}])
  const guest=members[1]
  await sync(h,[1,2]);await sync(guest,[3,4])
  // Replacing one transport must not discard messages for other members.
  await Promise.all([resume(h).then(check(h,8)),resume(guest).then(check(guest,8))])
  assert.deepEqual(await sync(h),Buffer.from([255]))
  assert.deepEqual(await sync(guest),Buffer.from([255]))
  assert.deepEqual(await sync(members[2]),Buffer.from([255,0,2,0,1,2,guest.slot,2,0,3,4]))
  await Promise.all(members.map(m=>resume(m).then(check(m,8))))
  await join(h,409)
  await sync(guest,[10])
  assert.deepEqual(await sync(h),Buffer.from([255,guest.slot,1,0,10]))
  await req(endpoint(h,'resume'),'x',h,400)
  await req(endpoint(h,'resume'),'',null,403)
  await resume({...h,token:'unknown'},403)
  await leave(guest)
  await resume(guest,403)
  const other=await join(h)
  assert.equal(other.slot,guest.slot)
  await resume(guest,403)
  await leave(h)
  await resume(h,403);await resume(other,403)
  assert.deepEqual(await list(),[])
  console.log('PASS 8 occupied slots, exact version, host and guest recovery, peer queues, stale data, duplicate requests, clean leave and slot reuse')
}

async function fields(){
  const h=await create()
  const g=await join(h)
  assert.deepEqual((await list())[0].fields,{})
  assert.deepEqual(await update(h,snap),{ok:true})
  await update(g,{zone:1},403)
  await req(endpoint(h,'join'),{...tag,fields:snap},null,400)
  for(const invalid of [{x:1.5},{q:'1'},{bad:true},{x:2147483648},{x:-2147483649},
                         {Upper:1},{'2':3},{abcdefghijklm:1},{a:1,b:2,c:3,d:4,e:5},null,[]]){
    await update(h,invalid,400)
  }
  for(const invalid of ['{}','{"fields":{"x":1,"x":2}}','{"fields":{},"fields":{}}','{"fields":{},"other":1}']){
    await req(endpoint(h,'fields'),invalid,h,400)
  }
  await req(endpoint(h,'fields'),'x'.repeat(1025),h,413)
  for(const invalid of [{fields:null},{fields:{wrong:2.3}},{private:true,fields:snap}]){
    await req('',{...opts,...invalid},null,400)
  }
  assert.deepEqual((await list())[0].fields,snap)
  await update(h,{mode:5})
  assert.deepEqual((await list())[0].fields,{mode:5})
  await update(h,{})
  assert.deepEqual((await list())[0].fields,{})
  const secret=await create({private:true,capacity:2})
  const peer=await join(secret)
  await update(secret,snap,403)
  await resume({...secret,token:h.token},403)
  await update({...h,token:secret.token},snap,403)
  await resume(peer).then(check(peer,2))
  await resume(secret).then(check(secret,2))
  assert.deepEqual((await list()).map(r=>r.id),[h.id])
  await leave(secret);await leave(h)
  console.log('PASS host-only snapshots, malformed/duplicate/oversized data, clear, cross-room rejection and private 2-player resume')
}

async function expiry(){
  const h=await create({capacity:2}), g=await join(h)
  const idle=await create({capacity:2}), active=await join(idle)
  await wait(32000)
  await resume(h).then(check(h,2))
  await resume(active).then(check(active,2))
  await wait(30400)
  await resume(g,403)
  await resume(idle,403);await resume(active,403)
  await resume(h).then(check(h,1))
  assert.deepEqual((await list()).map(r=>r.id),[h.id])
  const replacement=await join(h)
  assert.equal(replacement.slot,g.slot)
  await leave(h)
  console.log('PASS expiry invalidates inactive guest or whole group on host loss, resumed host retained and expired slot reusable')
}
async function main(){
  await recovery()
  await wait(1100) // Keep suites in distinct request burst windows.
  await fields()
  if(process.argv.includes('--expiry'))await expiry()
}
main().catch(e=>{console.error(e);process.exitCode=1})
