// node agent/test.mjs path/to/LanClip.exe
import {spawn,execFile} from "node:child_process";
import {createInterface} from "node:readline";
import {promisify} from "node:util";
import {createHash,randomBytes,randomUUID} from "node:crypto";
import {setTimeout as delay} from "node:timers/promises";
import {mkdtemp,readFile,writeFile,unlink,rmdir} from "node:fs/promises";
import {tmpdir} from "node:os";
import {join} from "node:path";
import {fileURLToPath} from "node:url";
import assert from "node:assert/strict";

const dir=await mkdtemp(join(tmpdir(),"lanclip-test-"));
const log=join(dir,"agent.log");
const client=fileURLToPath(new URL("./lanclip.mjs",import.meta.url));
const id=randomUUID().replaceAll("-","");
const opts={windowsHide:true,env:{...process.env,LANCLIP_TEST_ID:id}};
const app=spawn(process.argv[2],["--test","--agent",log,id],opts);
const exit=new Promise(resolve=>app.once("exit",resolve));
const plugin=spawn(process.execPath,[client,"mcp"],opts);
const lines=createInterface({input:plugin.stdout})[Symbol.asyncIterator]();
const cli=async(...args)=>JSON.parse((await promisify(execFile)(process.execPath,[client,...args],opts)).stdout);
let seq=0;
async function rpc(method,params={}){
  plugin.stdin.write(JSON.stringify({jsonrpc:"2.0",id:++seq,method,params})+"\n");
  const response=JSON.parse((await lines.next()).value);
  assert.equal(response.id,seq);
  return response.result;
}
async function tool(name,args={}){
  const reply=await rpc("tools/call",{name,arguments:args});
  return JSON.parse(reply.content[0].text);
}
try{
  assert.equal((await rpc("initialize",{protocolVersion:"2025-06-18"})).protocolVersion,"2025-06-18");
  plugin.stdin.write('{"jsonrpc":"2.0","method":"notifications/initialized"}\n');
  assert.equal((await rpc("tools/list")).tools.length,3);
  let ready=false;
  for(let i=0;i<80;i++){
    if((await tool("lanclip_status")).canSend){ready=true;break;}
    await delay(200);
  }
  assert.ok(ready);
  assert.equal((await cli("status")).connected,true);
  for(const path of [dir,"\\\\host\\share\\a.txt","missing.txt",join(dir,"missing"),"C:\\note.txt:stream"])
    assert.equal((await tool("lanclip_send_file",{path})).ok,false);
  const paths=[join(dir,"测试 资料 A.bin"),join(dir,"文档 无内容.txt")];
  const contents=[randomBytes(1500000),Buffer.alloc(0)];
  for(const i of [0,1])await writeFile(paths[i],contents[i]);
  const [a,b]=await Promise.all([tool("lanclip_send_file",{path:paths[0]}),cli("send",paths[1])]);
  assert.equal(a.saved,true);
  assert.equal(b.saved,true);
  assert.notEqual(a.id,b.id);
  assert.equal((await cli("job",a.id)).bytes,contents[0].length);
  assert.equal((await tool("lanclip_job",{id:b.id})).state,"saved");
  for(const data of contents)assert.ok((await readFile(log,"utf8")).includes(createHash("sha256").update(data).digest("hex").toUpperCase()));
  console.log("MCP handshake, tools/list, rejection, concurrent CLI + MCP, Unicode, zero bytes, SHA256, cross-client receipt PASS");
}finally{
  plugin.stdin.end();
  await writeFile(log+".stop","");
  const code=await exit;
  const reports=await readFile(log,"utf8");
  console.log(reports);
  for(const file of [log,log+".stop",join(dir,"测试 资料 A.bin"),join(dir,"文档 无内容.txt")])
    await unlink(file).catch(e=>{if(e.code!=="ENOENT")throw e;});
  await rmdir(dir);
  assert.equal(code,0);
}
