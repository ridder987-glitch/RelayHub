'use strict';
const assert=require('node:assert/strict');
const port=Number(process.argv[2]);
assert(Number.isInteger(port)&&port>1024&&port<=65535);
const root='http://127.0.0.1:'+port+'/v1/rooms';
const game='a'.repeat(32),other='a'.repeat(31)+'b';
const occ={'X-3DS-Occupancy':'1'};
const meta=value=>({'X-RelayHub-Fields':typeof value==='string'?value:JSON.stringify(value)});
async function request(path,token,headers={},body,expected=200){
    const r=await fetch(root+path,{method:path.startsWith('?')?'GET':'POST',
        headers:{...headers,...(token?{Authorization:'Bearer '+token}:{}),...(body?{'Content-Type':'application/json'}:{})},
        body:JSON.stringify(body),signal:AbortSignal.timeout(4000)});
    assert.equal(r.status,expected);
    return r.json();
}
async function run(){
    const payload={game,name:'Night track',protocol:'udp',port:38110};
    const host=await request('',null,meta({map:1}),payload,201);
    const hidden=await request('',null,meta({map:7}),{...payload,private:true,port:38111},201);
    const path='/'+host.id+'/';
    const list=async (tag=game,h=occ)=>(await request('?game='+tag,null,h)).rooms;
    const row={id:host.id,name:payload.name,protocol:'udp'};
    assert.deepEqual(await list(other),[]);
    assert.deepEqual(await list(game,{}),[row]);
    for(const value of ['{"map":1,"map":3}','{"MAP":1}','{"map":1.3}','{"name":"text"}','{"level":2147483648}']){
        await request(path+'heartbeat',host.token,meta(value));
        assert.deepEqual(await list(),[{...row,players:1,fields:{map:1}}]);
    }
    const guest=await request(path+'join',null,meta({map:2}));
    await request(path+'heartbeat',guest.token,meta({map:4}),null,404);
    assert.deepEqual(await list(),[]);
    const success=await request(path+'close',host.token,{...occ,...meta({map:3,round:2}),'X-3DS-Connection':'direct'});
    assert.equal(success.presence,true);
    assert.deepEqual(await list(),[{...row,players:2,fields:{map:3,round:2}}]);
    await request(path+'heartbeat',host.token,meta({}));
    assert.deepEqual(await list(),[{...row,players:2}]);
    await request(path+'close',host.token);
    await request('/'+hidden.id+'/close',hidden.token);
    assert.deepEqual(await list(),[]);
    console.log('PASS exact v1 version tags, private isolation, host fields, malformed and guest rejection, direct listing, clear and final close');
}
run().catch(e=>{console.error(e);process.exitCode=1;});
