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
    private var partial=""
    @Volatile private var offset=0L
    private val parts=app.getSharedPreferences("partial",0)
    @Synchronized fun clean(){
        for((key,v) in parts.all){
            val raw=v.toString()
            if((raw.substringBefore('|').toLongOrNull()?:0)<System.currentTimeMillis()-86400000 && key!=partial){
                discard(Uri.parse(raw.substringAfter('|')))
                parts.edit().remove(key).apply()
            }
        }
    }
    private fun discard(uri:Uri){
        runCatching{resolver.delete(uri,MediaStore.MediaColumns.IS_PENDING+"=1",null)}
    }
    private var incoming:ByteArray?=null
    private var dest:Uri?=null
    private var out:OutputStream?=null
    private var digest=MessageDigest.getInstance("SHA-256")
    private var expected=-1L
    private var written=0L
    @Volatile private var session=0L
    @Volatile private var waiter:Pair<ByteArray,CompletableFuture<Boolean>>?=null
    private var incomingJob=""
    @Volatile private var outgoingJob=""
    @Volatile private var finishing=false
    @Synchronized fun cancel(id:String){
        if(id==incomingJob){if(partial.isNotEmpty())incoming?.let{send(packet(7,it))};abandon("已取消");return}
        if(id==outgoingJob && !finishing){
            FileLog.update(app,id,state="取消中")
            waiter?.second?.complete(false)
        }
    }
    private fun abandon(result:String="已中断"){
        if(incomingJob.isNotEmpty())FileLog.update(app,incomingJob,state=result)
        incomingJob=""
        runCatching{out?.close()};out=null
        if(partial.isEmpty() || result!="已中断"){
            dest?.let{discard(it)}
            if(partial.isNotEmpty())parts.edit().remove(partial).apply()
        }
        partial="";dest=null;incoming=null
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
            waiter?.let{(key,ack)->if(key.contentEquals(id)){
                if(frame.size==26)offset=ByteBuffer.wrap(frame,18,8).long
                ack.complete(frame.size in listOf(18,26) && frame[17].toInt()==1)
            }}
            return
        }
        if(type==7){
            if(id.contentEquals(incoming))abandon("已取消")
            if(waiter?.first?.contentEquals(id)==true && outgoingJob.isNotEmpty())cancel(outgoingJob)
            return
        }
        val success=runCatching{
            if(type==3 || type==10){
                require(frame.size in 26..1050)
                abandon()
                expected=ByteBuffer.wrap(frame,17,8).long
                require(expected in -1L..MAX_FILE)
                val name=safe(String(frame,25,frame.size-25,Charsets.UTF_8))
                incoming=id;written=0;digest.reset()
                incomingJob=FileLog.begin(app,name,expected)
                val meta=ContentValues().apply{
                    put(MediaStore.MediaColumns.DISPLAY_NAME,name)
                    put(MediaStore.MediaColumns.RELATIVE_PATH,INBOX)
                    put(MediaStore.MediaColumns.MIME_TYPE,android.webkit.MimeTypeMap.getSingleton()
                        .getMimeTypeFromExtension(name.substringAfterLast('.', "").lowercase()) ?: "application/octet-stream")
                    put(MediaStore.MediaColumns.IS_PENDING,1)
                }
                if(type==10)partial=android.util.Base64.encodeToString(id,android.util.Base64.NO_WRAP)
                val existing=if(partial.isEmpty())null else parts.getString(partial,null)?.substringAfter('|')?.let{Uri.parse(it)}
                val prior=existing?.takeIf{uri->runCatching{
                    resolver.query(uri,arrayOf(MediaStore.MediaColumns.IS_PENDING),null,null,null)?.use{it.moveToFirst() && it.getInt(0)==1}==true
                }.getOrDefault(false)}
                val uri=prior?:requireNotNull(resolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI,meta))
                dest=uri
                if(partial.isNotEmpty())parts.edit().putString(partial,System.currentTimeMillis().toString()+"|"+uri).apply()
                if(prior!=null)requireNotNull(resolver.openInputStream(uri)).use{stream->
                    val block=ByteArray(CHUNK)
                    while(true){
                        val n=stream.read(block)
                        if(n<0)break
                        written+=n;require(written<=expected);digest.update(block,0,n)
                    }
                }
                out=requireNotNull(resolver.openOutputStream(uri,if(prior==null)"w" else "wa"))
                FileLog.update(app,incomingJob,written)
                report("正在接收 · $name")
            }else{
                require(id.contentEquals(incoming))
                val stream=requireNotNull(out)
                when(type){
                    4->{
                        val n=frame.size-17
                        require(n in 1..CHUNK && written+n<=if(expected<0)MAX_FILE else expected)
                        stream.write(frame,17,n);digest.update(frame,17,n);written+=n
                        FileLog.update(app,incomingJob,written)
                    }
                    5->{
                        require(frame.size==49 && (expected<0 || expected==written) && digest.digest().contentEquals(frame.copyOfRange(17,49)))
                        stream.close();out=null
                        val values=ContentValues().apply{put(MediaStore.MediaColumns.IS_PENDING,0)}
                        check(resolver.update(requireNotNull(dest),values,null,null)==1)
                        val saved=dest
                        if(partial.isNotEmpty())parts.edit().remove(partial).apply()
                        partial="";dest=null;incoming=null
                        FileLog.update(app,incomingJob,written,"已保存",saved);incomingJob=""
                        report("已保存到 下载 / 随贴")
                    }
                    else->error("未知文件消息")
                }
            }
        }.onFailure{if(id.contentEquals(incoming))abandon("失败");report("接收失败，请检查剩余空间")}.isSuccess
        send(packet(6,id,if(success && type==10)ByteBuffer.allocate(9).put(1).putLong(written).array() else byteArrayOf(if(success)1 else 0)))
    }
    fun transfer(item:ParcelItem,modern:Boolean){
        val epoch=session
        val uuid=UUID.fromString(item.id)
        val id=ByteBuffer.allocate(16).putLong(uuid.mostSignificantBits).putLong(uuid.leastSignificantBits).array()
        offset=0
        fun exchange(type:Int,data:ByteArray){
            val ack=CompletableFuture<Boolean>()
            waiter=id to ack
            check(!FileLog.cancelled(outgoingJob) && session==epoch && send(packet(type,id,data)) && ack.get(if(type==10)180L else 30L,TimeUnit.SECONDS))
        }
        val name=item.name
        val length=item.size
        outgoingJob=FileLog.begin(app,name,length,Uri.parse("lanclip:"+item.id),item.id)
        try{
            require(length in -1..MAX_FILE)
            item.file(app).inputStream().use{stream->
                exchange(if(modern)10 else 3,ByteBuffer.allocate(8).putLong(length).array()+name.toByteArray())
                val hash=MessageDigest.getInstance("SHA-256")
                val buf=ByteArray(CHUNK)
                var sent=0L
                require(offset in 0..length)
                while(sent<offset){
                    check(!FileLog.cancelled(outgoingJob) && session==epoch)
                    val n=stream.read(buf,0,minOf(CHUNK.toLong(),offset-sent).toInt())
                    check(n>0);hash.update(buf,0,n);sent+=n
                }
                FileLog.update(app,outgoingJob,sent)
                while(true){
                    val n=stream.read(buf)
                    if(n<0)break
                    if(n==0)continue
                    sent+=n;require(sent<=MAX_FILE);hash.update(buf,0,n)
                    exchange(4,if(n==CHUNK)buf else buf.copyOf(n))
                    FileLog.update(app,outgoingJob,sent)
                    report(if(length>0)"发送中 "+sent*100/length+"% · "+name else "发送中 · "+name)
                }
                finishing=true
                exchange(5,hash.digest())
                FileLog.update(app,outgoingJob,sent,"已保存")
            }
        }catch(e:Exception){
            val cancelled=FileLog.cancelled(outgoingJob)
            FileLog.update(app,outgoingJob,state=if(cancelled)"已取消" else "未确认")
            if(session==epoch && (!modern || cancelled))send(packet(7,id))
            if(cancelled)throw java.util.concurrent.CancellationException()
            throw e
        }finally{waiter=null;outgoingJob="";finishing=false}
    }
}
