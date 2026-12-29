#!/usr/bin/env node
// No clipboard access, desktop automation, package downloads or network listener.
import { createConnection } from "node:net";
import { randomUUID } from "node:crypto";
import { createInterface } from "node:readline";
import { setTimeout as delay } from "node:timers/promises";

const test = process.env.LANCLIP_TEST_ID;
if (test && !/^[0-9a-f]{32}$/.test(test)) throw Error("Invalid test id");
const pipe = "\\\\.\\pipe\\LanClip.Agent." + (test ? "test." + test : "v1");
const names = ["lanclip_status","lanclip_send_file","lanclip_job"];
const uuid = /^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/i;
const wait = {type:"integer",minimum:0,maximum:30,description:"等待保存回执的秒数。超时后用原 ID 查询，不要重复发送。"};
const tools = [
  ["检查本机随贴与已配对手机的连接、暂停和排队状态。",{},[]],
  ["仅在用户明确要求时，将指定本地文件发送到已配对手机。只在 saved=true 时报告已保存。每个文件调用一次。",
    {path:{type:"string",description:"本地普通文件的完整 Windows 绝对路径"},
     allowOffline:{type:"boolean",default:false,description:"仅在用户要求离线排队时开启。副本保留至发送成功或到期。"},
     waitSeconds:{...wait,default:10}},["path"]],
  ["只按已有随贴任务 ID 查询文件传输结果。只有 saved=true 表示手机已确认保存。",
    {id:{type:"string",format:"uuid"},waitSeconds:{...wait,default:0}},["id"]]
].map(([description,properties,required],index)=>({
  name:names[index],description,inputSchema:{type:"object",properties,required,additionalProperties:false},
  annotations:{readOnlyHint:index!==1,destructiveHint:false,idempotentHint:index!==1,openWorldHint:index===1}
}));

function call(request) {
  return new Promise((resolve,reject)=>{
    const socket=createConnection(pipe);
    let data="";
    socket.setEncoding("utf8");
    socket.setTimeout(12000,()=>socket.destroy(Error("timeout")));
    socket.once("connect",()=>socket.write(JSON.stringify(request)+"\n"));
    socket.on("data",part=>{
      data+=part;
      if(data.length>65536)socket.destroy(Error("oversize"));
    });
    socket.on("error",e=>reject(Error(["ENOENT","ECONNREFUSED"].includes(e.code)
      ?"本机接口未启动，请先运行随贴电脑端 1.8.1 或更高版本。":"随贴接口连接异常，请检查本机进程和权限。")));
    socket.once("end",()=>{
      try{resolve(JSON.parse(data));}
      catch{reject(Error("随贴未返回有效结果。"));}
    });
  });
}
async function invoke(name,args={}) {
  const i=names.indexOf(name);
  if(i<0 || !args || typeof args!=="object" || Array.isArray(args) ||
      Object.keys(args).some(k=>!Object.hasOwn(tools[i].inputSchema.properties,k)))return {ok:false,error:"未知工具或参数"};
  const seconds=args.waitSeconds??(i===1?10:0);
  if(!Number.isInteger(seconds)||seconds<0||seconds>30)return {ok:false,error:"waitSeconds 应为 0 至 30 的整数"};
  if(i===1 && (typeof args.path!=="string" || !/^[a-z]:[\\/]/i.test(args.path) || args.path.length>32000 ||
      "allowOffline" in args && typeof args.allowOffline!=="boolean"))return {ok:false,error:"请提供本地绝对路径和有效的离线选项"};
  if(i===2 && (typeof args.id!=="string" || !uuid.test(args.id)))return {ok:false,error:"无效任务 ID"};
  const id=i===1?randomUUID():args.id;
  try{
    if(i===0)return await call({op:"status"});
    const query={op:"job",id};
    let result=await call(i===1?{op:"send",id,path:args.path,allowOffline:args.allowOffline===true}:query);
    const until=Date.now()+seconds*1000;
    while(result.ok && ["preparing","sending","queued"].includes(result.state) && Date.now()<until){
      if(result.state==="queued" && !result.connected)break;
      await delay(350);
      result=await call(query);
    }
    return result;
  }catch(e){return {ok:false,id,error:e.message};}
}
function write(message){process.stdout.write(JSON.stringify(message)+"\n");}
async function rpc(line){
  let req;
  try{req=JSON.parse(line);}catch{write({jsonrpc:"2.0",id:null,error:{code:-32700,message:"Parse error"}});return;}
  const id=req?.id;
  const reply=result=>write({jsonrpc:"2.0",id,result});
  const error=(code,message)=>write({jsonrpc:"2.0",id:id??null,error:{code,message}});
  if(req?.jsonrpc!=="2.0" || typeof req.method!=="string")return error(-32600,"Invalid Request");
  if(id===undefined)return;
  const params=req.params??{};
  switch(req.method){
    case "initialize":{
      const versions=["2025-11-25","2025-06-18","2025-03-26","2024-11-05"];
      return reply({protocolVersion:versions.includes(params.protocolVersion)?params.protocolVersion:versions[0],
        capabilities:{tools:{}},serverInfo:{name:"lanclip",version:"1.8.1"}});
    }
    case "ping":return reply({});
    case "tools/list":return reply({tools});
    case "tools/call":{
      if(!names.includes(params.name))return error(-32602,"Unknown tool");
      const result=await invoke(params.name,params.arguments);
      return reply({content:[{type:"text",text:JSON.stringify(result)}],isError:!result.ok});
    }
    default:return error(-32601,"Method not found");
  }
}
const [cmd,...rest]=process.argv.slice(2);
if(cmd==="mcp" || cmd==="--mcp"){
  const lines=createInterface({input:process.stdin,crlfDelay:Infinity,terminal:false});
  for await(const line of lines)if(line.trim())void rpc(line);
}else{
  const args={};
  const items=[];
  for(let i=0;i<rest.length;i++){
    if(rest[i]==="--queue")args.allowOffline=true;
    else if(rest[i]==="--wait")args.waitSeconds=Number(rest[++i]);
    else items.push(rest[i]);
  }
  if(cmd==="status" && rest.length===0){
    const result=await invoke(names[0]);
    if(!result.ok)process.exitCode=1;
    write(result);
  }
  else if(cmd==="job" && items.length===1 || cmd==="send" && items.length){
    const results=[];
    for(const item of items)results.push(await invoke(cmd==="job"?names[2]:names[1],cmd==="job"?{...args,id:item}:{...args,path:item}));
    write(results.length===1?results[0]:results);
    process.exitCode=results.some(r=>!r.ok)?1:results.every(r=>r.saved)?0:2;
  }else{
    write({usage:["lanclip status","lanclip send <absolute-file> [...] [--queue] [--wait 0-30]","lanclip job <id> [--wait 0-30]","lanclip mcp"]});
    if(!["--help","help",undefined].includes(cmd))process.exitCode=1;
  }
}
