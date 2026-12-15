package cn.lanclip

import android.content.*
import android.net.Uri
import android.provider.MediaStore
import android.provider.OpenableColumns
import java.io.*
import java.nio.ByteBuffer
import java.security.MessageDigest
import java.util.UUID
import java.util.concurrent.CompletableFuture
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean

private const val CHUNK=512*1024
private const val MAX_FILE=8L*1024*1024*1024
internal const val INBOX="Download/随贴/"
private fun packet(type:Int,id:ByteArray,payload:ByteArray=byteArrayOf())=byteArrayOf(type.toByte())+id+payload
private fun safe(raw:String)=raw.map{c->if(c.isISOControl() || c.category==CharCategory.FORMAT || c in "\\/:*?\"<>|") '_' else c}
    .joinToString("").trim(' ','.').ifEmpty{"文件"}.let{if(it.length>100)it.take(70)+"_"+it.takeLast(25) else it}

internal class Transfers(private val app:Context,private val send:(ByteArray)->Boolean,private val report:(String)->Unit){
    private val resolver=app.contentResolver
    private val busy=AtomicBoolean()
    private var incoming:ByteArray?=null
    private var dest:Uri?=null
    private var out:OutputStream?=null
    private var digest=MessageDigest.getInstance("SHA-256")
    private var expected=-1L
    private var written=0L
    @Volatile private var session=0L
    @Volatile private var waiter:Pair<ByteArray,CompletableFuture<Boolean>>?=null
    private fun abandon(){
        runCatching{out?.close()};out=null
        dest?.let{runCatching{resolver.delete(it,null,null)}};dest=null;incoming=null
    }
    @Synchronized fun disconnect(){
        session++
        waiter?.second?.complete(false)
        abandon()
    }
    @Synchronized fun handle(frame:ByteArray){
        if(frame.size<17)return
        val id=frame.copyOfRange(1,17)
        val type=frame[0].toInt()
        if(type==6){
            waiter?.let{(key,ack)->if(key.contentEquals(id))ack.complete(frame.size==18 && frame[17].toInt()==1)}
            return
        }
        if(type==7){if(id.contentEquals(incoming))abandon();return}
        val success=runCatching{
            if(type==3){
                require(frame.size in 26..1050)
                abandon()
                expected=ByteBuffer.wrap(frame,17,8).long
                require(expected in -1L..MAX_FILE)
                val name=safe(String(frame,25,frame.size-25,Charsets.UTF_8))
                incoming=id;written=0;digest.reset()
                val meta=ContentValues().apply{
                    put(MediaStore.MediaColumns.DISPLAY_NAME,name)
                    put(MediaStore.MediaColumns.RELATIVE_PATH,INBOX)
                    put(MediaStore.MediaColumns.MIME_TYPE,android.webkit.MimeTypeMap.getSingleton()
                        .getMimeTypeFromExtension(name.substringAfterLast('.', "").lowercase()) ?: "application/octet-stream")
                    put(MediaStore.MediaColumns.IS_PENDING,1)
                }
                val uri=requireNotNull(resolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI,meta))
                dest=uri
                out=requireNotNull(resolver.openOutputStream(uri))
                report("正在接收 · $name")
            }else{
                require(id.contentEquals(incoming))
                val stream=requireNotNull(out)
                when(type){
                    4->{
                        val n=frame.size-17
                        require(n in 1..CHUNK && written+n<=if(expected<0)MAX_FILE else expected)
                        stream.write(frame,17,n);digest.update(frame,17,n);written+=n
                    }
                    5->{
                        require(frame.size==49 && (expected<0 || expected==written) && digest.digest().contentEquals(frame.copyOfRange(17,49)))
                        stream.close();out=null
                        val values=ContentValues().apply{put(MediaStore.MediaColumns.IS_PENDING,0)}
                        check(resolver.update(requireNotNull(dest),values,null,null)==1)
                        dest=null;incoming=null
                        report("已保存到 下载 / 随贴")
                    }
                    else->error("未知文件消息")
                }
            }
        }.onFailure{if(id.contentEquals(incoming))abandon();report("接收失败，请检查剩余空间")}.isSuccess
        send(packet(6,id,byteArrayOf(if(success)1 else 0)))
    }
    private fun transfer(uri:Uri,epoch:Long){
        require(uri.scheme=="content")
        val uuid=UUID.randomUUID()
        val id=ByteBuffer.allocate(16).putLong(uuid.mostSignificantBits).putLong(uuid.leastSignificantBits).array()
        fun exchange(type:Int,data:ByteArray){
            val ack=CompletableFuture<Boolean>()
            waiter=id to ack
            check(session==epoch && send(packet(type,id,data)) && ack.get(30,TimeUnit.SECONDS))
        }
        var name="文件"
        var length=-1L
        resolver.query(uri,arrayOf(OpenableColumns.DISPLAY_NAME,OpenableColumns.SIZE),null,null,null)?.use{c->
            if(c.moveToFirst()){
                c.getColumnIndex(OpenableColumns.DISPLAY_NAME).takeIf{it>=0}?.let{name=safe(c.getString(it).orEmpty())}
                c.getColumnIndex(OpenableColumns.SIZE).takeIf{it>=0 && !c.isNull(it)}?.let{length=c.getLong(it)}
            }
        }
        require(length in -1..MAX_FILE)
        try{
            requireNotNull(resolver.openInputStream(uri)).use{stream->
                exchange(3,ByteBuffer.allocate(8).putLong(length).array()+name.toByteArray())
                val hash=MessageDigest.getInstance("SHA-256")
                val buf=ByteArray(CHUNK)
                var sent=0L
                while(true){
                    val n=stream.read(buf)
                    if(n<0)break
                    if(n==0)continue
                    sent+=n;require(sent<=MAX_FILE);hash.update(buf,0,n)
                    exchange(4,if(n==CHUNK)buf else buf.copyOf(n))
                    report(if(length>0)"发送中 "+sent*100/length+"% · "+name else "发送中 · "+name)
                }
                exchange(5,hash.digest())
            }
        }catch(e:Exception){if(session==epoch)send(packet(7,id));throw e}
        finally{waiter=null}
    }
    fun start(uris:List<Uri>,done:(String)->Unit):Boolean{
        if(uris.isEmpty() || !busy.compareAndSet(false,true))return false
        val epoch=session
        Thread({
            var count=0
            val msg=try{
                for(uri in uris){transfer(uri,epoch);count++}
                "电脑已保存 $count 个文件"
            }catch(_:Exception){"已确认 $count 个，请检查连接、读取权限和 8 GiB 限制"}
            finally{busy.set(false)}
            report(msg);done(msg)
        },"lanclip-files").start()
        return true
    }
}
