package cn.lanclip

import android.Manifest
import android.content.*
import android.content.pm.PackageManager
import android.graphics.Bitmap
import android.graphics.ImageDecoder
import android.net.Uri
import android.provider.MediaStore
import java.io.ByteArrayOutputStream

private const val VOLUME=MediaStore.VOLUME_EXTERNAL_PRIMARY
private val images=MediaStore.Images.Media.getContentUri(VOLUME)
private fun screenshot(path:String)=path.substringAfterLast('/').lowercase() in
    setOf("screenshots","screenshot","截图","屏幕截图","截屏")
internal fun Context.canReadImages()=checkSelfPermission(Manifest.permission.READ_MEDIA_IMAGES)==PackageManager.PERMISSION_GRANTED
internal fun Context.selectedAlbums()=settings.getStringSet("albums",null).orEmpty().toSet()

internal fun Context.albumPaths():List<String>{
    val found=sortedSetOf<String>()
    found.addAll(selectedAlbums())
    contentResolver.query(images,arrayOf("relative_path"),"is_pending=0 AND is_trashed=0",null,null)?.use{ rows->
        while(rows.moveToNext()){
            val dir=rows.getString(0)?.trimEnd('/') ?: continue
            if(dir.isNotBlank() && !screenshot(dir) && dir!="Download/随贴")found.add(dir)
        }
    }
    return found.toList()
}

// Keep a separate lower bound for every period of consent and connectivity.
// Pending files become visible on publication, possibly after other images.
internal class Albums(private val app:Context, private val send:(ByteArray)->Boolean,private val report:(String)->Unit) {
    private var version:String?=null
    private var start=0L
    private var scanned=0L
    private val handled=HashSet<Long>()
    fun reset(){
        version=null
        handled.clear()
        if(!app.canReadImages() || (!app.settings.getBoolean("shots",false) && app.selectedAlbums().isEmpty()))return
        val v=MediaStore.getVersion(app,VOLUME) ?: return
        start=MediaStore.getGeneration(app,VOLUME)
        scanned=start
        version=v
    }
    fun scan(){
        if(!app.canReadImages())return
        if(version==null || MediaStore.getVersion(app,VOLUME)!=version){reset();return}
        val end=MediaStore.getGeneration(app,VOLUME)
        if(end<=scanned)return
        val dirs=app.selectedAlbums()
        val shots=app.settings.getBoolean("shots",false)
        val args=arrayOf(start.toString(),scanned.toString(),end.toString())
        app.contentResolver.query(images,arrayOf("_id","relative_path","_size","mime_type"),
            "generation_added>? AND generation_modified>? AND generation_modified<=? AND is_pending=0 AND is_trashed=0",
            args,"generation_added ASC, _id ASC")?.use{r->
            while(r.moveToNext()){
                val id=r.getLong(0)
                val dir=r.getString(1)?.trimEnd('/') ?: continue
                val shot=screenshot(dir)
                if(if(shot) !shots else dir !in dirs || dir=="Download/随贴")continue
                if(r.getLong(2)<=0 || !handled.add(id))continue
                if(r.getLong(2)>LIMIT){report("图片超过 16 MiB，已跳过");continue}
                runCatching{
                    val uri=ContentUris.withAppendedId(images,id)
                    val frame=readImage(uri,r.getString(3))
                    if(!app.canReadImages() || (if(shot) !app.settings.getBoolean("shots",false) else dir !in app.selectedAlbums()))return
                    if(send(frame))report(if(shot)"已发送新截图" else "已发送相册新图片")
                    else report("图片未发出，请检查连接")
                }.onFailure{report("图片过大或无法读取，已跳过")}
            }
            scanned=end
        }
    }
    private fun readImage(uri:Uri,mime:String?):ByteArray{
        val out=object:ByteArrayOutputStream(){
            override fun write(b:ByteArray,off:Int,len:Int){
                require(count+len<=LIMIT+1)
                super.write(b,off,len)
            }
        }
        out.write(2)
        val resolver=app.contentResolver
        if(mime=="image/png" || mime=="image/jpeg"){
            requireNotNull(resolver.openInputStream(uri)).use{it.copyTo(out)}
        }else{
            val bitmap=ImageDecoder.decodeBitmap(ImageDecoder.createSource(resolver,uri)){d,info,_->
                d.allocator=ImageDecoder.ALLOCATOR_SOFTWARE
                val side=maxOf(info.size.width,info.size.height)
                if(side>4096)d.setTargetSampleSize((side+4095)/4096)
            }
            try{check(bitmap.compress(if(bitmap.hasAlpha()) Bitmap.CompressFormat.PNG else Bitmap.CompressFormat.JPEG,95,out))}
            finally{bitmap.recycle()}
        }
        require(out.size() in 2..LIMIT+1)
        return out.toByteArray()
    }
}
