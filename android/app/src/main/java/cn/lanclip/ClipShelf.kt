package cn.lanclip

import android.content.*
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.net.Uri
import androidx.core.content.FileProvider
import java.io.File
import java.util.UUID
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicInteger

// Private to this installation. Queue writes in arrival order and bound memory while the disk is busy.
internal object ClipShelf {
    val io=Executors.newSingleThreadExecutor()
    private val queued=AtomicInteger()
    private val generation=AtomicInteger()
    private fun dir(c:Context)=File(c.noBackupFilesDir,"shelf")
    data class Item(val file:File,val fromPc:Boolean,val picture:Boolean,val time:Long,val star:Boolean=File(file.path+".star").exists()){
        fun frame()=byteArrayOf(if(picture)2 else 1)+file.readBytes()
        fun snippet():String=file.reader().use{r->
            val chars=CharArray(180)
            val n=r.read(chars)
            if(n<=0)"" else String(chars,0,n)
        }
    }
    fun items(c:Context)=dir(c).listFiles().orEmpty().filter{it.extension=="img" || it.extension=="txt"}
        .sortedByDescending{it.name}.map{Item(it,"-pc-" in it.name,it.extension=="img",it.lastModified())}
    private var serial=0L
    fun record(context:Context,frame:ByteArray,fromPc:Boolean){
        val c=context.applicationContext
        if(!c.settings.getBoolean("keepHistory",true) || frame.size<2)return
        if(c.settings.getBoolean("filterCodes",true) && frame[0].toInt()==1 && frame.size<=80 && String(frame,1,frame.size-1).trim().matches(Regex("[0-9]{4,8}")))return
        val epoch=generation.get()
        if(queued.addAndGet(frame.size)>48*1024*1024){queued.addAndGet(-frame.size);return}
        io.execute{
            try{
                if(epoch!=generation.get() || !c.settings.getBoolean("keepHistory",true))return@execute
                val folder=dir(c).apply{mkdirs()}
                val previous=items(c)
                val ext=if(frame[0].toInt()==2)"img" else "txt"
                val last=previous.firstOrNull()?.file
                if(last!=null && last.extension==ext && last.length()==frame.size-1L &&
                    last.readBytes().let{java.util.Arrays.equals(it,0,it.size,frame,1,frame.size)})return@execute
                serial=maxOf(serial+1,System.currentTimeMillis(),(last?.name?.substringBefore('-')?.toLongOrNull()?:0)+1)
                val name="$serial-"+(if(fromPc)"pc" else "phone")+"-"+UUID.randomUUID()
                val tmp=File(folder,"writing.tmp")
                tmp.outputStream().use{it.write(frame,1,frame.size-1)}
                check(tmp.renameTo(File(folder,"$name.$ext")))
                previous.filterNot{it.star}.drop(49).forEach{it.file.delete()}
            }catch(_:Exception){File(dir(c),"writing.tmp").delete()}
            finally{queued.addAndGet(-frame.size)}
        }
    }
    fun toggle(item:Item){
        val star=File(item.file.path+".star")
        if(item.star)star.delete() else if(item.file.exists())star.createNewFile()
    }
    fun delete(item:Item){item.file.delete();File(item.file.path+".star").delete()}
    fun clear(context:Context,keepStars:Boolean=false){
        generation.incrementAndGet()
        val c=context.applicationContext
        io.execute{if(keepStars)items(c).filterNot{it.star}.forEach{delete(it)} else dir(c).listFiles().orEmpty().forEach{it.delete()}}
    }
    fun thumb(open:()->java.io.InputStream?):Bitmap?=runCatching{
        val opt=BitmapFactory.Options().apply{inJustDecodeBounds=true;inSampleSize=1}
        open()?.use{BitmapFactory.decodeStream(it,null,opt)}
        while(maxOf(opt.outWidth,opt.outHeight)/opt.inSampleSize>360)opt.inSampleSize*=2
        opt.inJustDecodeBounds=false
        open()?.use{BitmapFactory.decodeStream(it,null,opt)}
    }.getOrNull()
    fun imageClip(c:Context,bytes:ByteArray):Pair<ClipData,String>{
        val dir=File(c.cacheDir,"received").apply{mkdirs()}
        val ext=if(bytes[1].toInt()==-1)"jpg" else "png"
        val file=File(dir,"clip-"+UUID.randomUUID()+".$ext")
        file.outputStream().use{it.write(bytes,1,bytes.size-1)}
        val uri=FileProvider.getUriForFile(c,c.packageName+".images",file)
        return ClipData.newUri(c.contentResolver,"随贴",uri) to file.name
    }
    @Synchronized fun placed(c:Context,name:String){
        c.settings.edit().putString("latest",name).apply()
        File(c.cacheDir,"received").listFiles()?.filter{it.name!=name}?.sortedByDescending{it.lastModified()}?.drop(4)?.forEach{it.delete()}
    }
}
