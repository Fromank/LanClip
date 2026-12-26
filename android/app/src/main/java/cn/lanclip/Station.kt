package cn.lanclip

import android.content.Context
import android.net.Uri
import android.provider.OpenableColumns
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.time.Instant
import java.util.UUID
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicBoolean

internal data class ParcelItem(val id:String,val name:String,val size:Long,val expires:Long,
                               val peer:String="",val offer:Boolean=false,val tries:Int=0){
    fun file(c:Context)=File(File(c.noBackupFilesDir,"station"),id)
    fun json()=JSONObject().put("Id",id).put("Name",name).put("Size",size).put("Expires",Instant.ofEpochMilli(expires).toString())
}

internal object Station {
    private val io=Executors.newSingleThreadExecutor()
    private val sender=Executors.newSingleThreadExecutor()
    private val busy=AtomicBoolean()
    @Volatile var current=""
    @Volatile var remote=listOf<ParcelItem>()
    @Volatile private var next=0L
    @Volatile private var broadcast=0L
    private var cleanup=0L
    private val staging=java.util.concurrent.ConcurrentHashMap.newKeySet<String>()
    private fun peer(c:Context)=c.settings.getString("pin","").orEmpty()
    private fun parse(data:String,local:Boolean):List<ParcelItem>{
        val arr=JSONArray(data)
        return (0 until minOf(50,arr.length())).map{i->
            val o=arr.getJSONObject(i)
            val name=o.getString("Name").filterNot{it.isISOControl() || it.category==CharCategory.FORMAT}.take(200)
            ParcelItem(UUID.fromString(o.getString("Id")).toString(),name,o.getLong("Size"),
                Instant.parse(o.getString("Expires")).toEpochMilli(),if(local)o.optString("peer") else "",
                local && o.optBoolean("offer"),if(local)o.optInt("tries") else 0)
        }
    }
    @Synchronized fun all(c:Context)=parse(c.settings.getString("station","[]")!!,true)
    private fun save(c:Context,items:List<ParcelItem>){
        val arr=JSONArray()
        items.forEach{arr.put(it.json().put("peer",it.peer).put("offer",it.offer).put("tries",it.tries))}
        c.settings.edit().putString("station",arr.toString()).apply()
        broadcast=0
    }
    @Synchronized fun remove(c:Context,id:String){
        val items=all(c)
        items.firstOrNull{it.id==id}?.file(c)?.delete()
        save(c,items.filterNot{it.id==id})
    }
    @Synchronized fun clear(c:Context){
        all(c).forEach{it.file(c).delete()}
        save(c,emptyList());reset()
    }
    @Synchronized fun retry(c:Context,id:String){
        save(c,all(c).map{if(it.id==id)it.copy(tries=0,offer=false) else it});next=0
    }
    fun reset(){remote=emptyList();broadcast=0;next=0}
    fun stage(context:Context,uris:List<Uri>,offer:Boolean,done:(String)->Unit){
        val c=context.applicationContext
        val pin=peer(c)
        io.execute{
            var count=0
            for(uri in uris)runCatching{
                require(uri.scheme=="content" && pin.isNotEmpty() && all(c).size<50)
                val id=UUID.randomUUID().toString()
                val name=c.contentResolver.query(uri,arrayOf(OpenableColumns.DISPLAY_NAME),null,null,null)?.use{
                    if(it.moveToFirst())it.getString(0) else null
                }.orEmpty().take(160).ifBlank{"文件"}
                val item=ParcelItem(id,name,0,System.currentTimeMillis()+86400000,pin,offer)
                val file=item.file(c)
                staging.add(id)
                try{
                    file.parentFile!!.mkdirs()
                    requireNotNull(c.contentResolver.openInputStream(uri)).use{input->
                        file.outputStream().use{out->
                            val buf=ByteArray(262144)
                            while(true){
                                val n=input.read(buf)
                                if(n<0)break
                                check(out.channel.position()+n<=8589934592L)
                                out.write(buf,0,n)
                            }
                        }
                    }
                    synchronized(this){
                        check(pin==peer(c))
                        save(c,all(c)+item.copy(size=file.length()))
                    }
                    count++
                }catch(t:Exception){file.delete();throw t}finally{staging.remove(id)}
            }
            val label=if(offer)"已放入中转站" else "已加入发送队列"
            done("$label $count / "+uris.size+if(count<uris.size)"，请检查空间、权限和 8 GiB 限制" else "")
        }
    }
    @Synchronized fun receive(c:Context,frame:ByteArray){
        if(frame.size>65536)return
        runCatching{
            val data=String(frame,1,frame.size-1,Charsets.UTF_8)
            if(frame[0].toInt()==11)remote=parse(data,false)
            else if(all(c).any{it.id==data && it.offer && it.peer==peer(c) && it.expires>System.currentTimeMillis()})retry(c,data)
        }
    }
    @Synchronized fun pump(c:Sync,wire:Wire,transfer:Transfers){
        val now=System.currentTimeMillis()
        if(now>=cleanup){
            cleanup=now+60000
            all(c).filter{it.id!=current && (it.expires<now || it.peer!=peer(c))}.forEach{remove(c,it.id)}
            val known=all(c).map{it.id}.toSet()
            File(c.noBackupFilesDir,"station").listFiles()?.filter{
                it.name !in known && it.name !in staging && it.lastModified()<now-86400000
            }?.forEach{it.delete()}
            transfer.clean()
        }
        if(!wire.filesReady)return
        val items=all(c).filter{it.peer==peer(c) && it.expires>now}
        val modern=wire.pcVersion.isNotEmpty()
        if(modern && now>=broadcast){
            val arr=JSONArray()
            items.filter{it.offer}.forEach{arr.put(it.json())}
            wire.send(byteArrayOf(11)+arr.toString().toByteArray())
            broadcast=now+8000
        }
        val item=items.firstOrNull{!it.offer && it.tries<3}?:return
        if(now<next || !busy.compareAndSet(false,true))return
        current=item.id
        sender.execute{
            try{
                if(c!==Sync.active || !wire.filesReady || item !in all(c))return@execute
                transfer.transfer(item,modern)
                remove(c,item.id)
                c.lastEvent="电脑已保存 · "+item.name
            }catch(_:java.util.concurrent.CancellationException){remove(c,item.id)}
            catch(_:Exception){
                synchronized(this){
                    val jobs=all(c)
                    if(item in jobs)save(c,(jobs-item)+item.copy(tries=item.tries+if(wire.filesReady)1 else 0))
                    next=System.currentTimeMillis()+4000
                }
                c.lastEvent="传输中断，请查看中转站"
            }finally{current="";busy.set(false)}
        }
    }
}
