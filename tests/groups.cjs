const assert=require('node:assert/strict');
const base='http://127.0.0.1:'+Number(process.argv[2]||41938)+'/v2/rooms'
const game='eight'+Date.now(),version=7;
async function call(path,body,token,status=200){
 let res=await fetch(base+path,{method:body==null?'GET':'POST',headers:token?{Authorization:'Bearer '+token}:{'Content-Type':'application/json'},body:body==null?null:token?body:JSON.stringify(body)});
 if(res.status!==status)throw Error(res.status+' '+path+' '+await res.text());
 return res.headers.get('content-type')?.startsWith('application/octet-stream')?Buffer.from(await res.arrayBuffer()):res.json()
}
const poll=(p,b=[],s)=>call('/'+p.id+'/sync',Buffer.from(b),p.token,s)
const leave=p=>call('/'+p.id+'/leave',Buffer.alloc(0),p.token)
async function test(){
 const info={game,version,name:'Lobby',capacity:8};
 const host=await call('',info),list=async()=> (await call('?game='+game+'&version=7')).rooms;
 assert.equal(host.slot,0);assert.equal((await list())[0].players,1)
 const join=(s=200,extra={})=>call('/'+host.id+'/join',{game,version,...extra},null,s)
 await join(404,{version:9});
 const all=[host,...await Promise.all(Array.from({length:7},()=>join()))];
 assert.equal(new Set(all.map(p=>p.slot)).size,8);await join(409);assert.equal((await list()).length,0)
 await poll({...host,token:'wrong'},[],403);await poll(host,Buffer.alloc(1025),413)
 let seen=all.map(()=>new Set());
 function read(b,i){assert.equal(b[0],255);for(let k=1;k<b.length;){let s=b[k++];let len=b.readUInt16LE(k);k+=2;assert.equal(len,1024);assert.notEqual(s,all[i].slot);assert.deepEqual(b.subarray(k,k+len),Buffer.alloc(len,s));k+=len;seen[i].add(s)}}
 for(let send of [true,false])await Promise.all(all.map(async(p,i)=>read(await poll(p,send?Buffer.alloc(1024,p.slot):[]),i)));
 for(let set of seen)assert.equal(set.size,7)
 await leave(all[3]);await poll(all[3],[],403);let repl=await join();assert.equal(repl.slot,all[3].slot);await leave(host);await poll(repl,[],403);
 const priv=await call('',{...info,private:true});assert.equal((await list()).length,0)
 await call('/'+priv.id+'/join',{game,version,code:'no'},null,404);
 await call('/'+priv.id+'/join',{game,version,code:priv.code});await leave(priv);
 console.log('PASS 8 participants, 56 directed deliveries, full, invalid session, oversize, slot reuse, closing, version isolation, private invite')
}
test().catch(e=>{console.error(e);process.exitCode=1})
