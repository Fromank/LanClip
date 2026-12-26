package cn.lanclip

import android.content.Context
import android.net.Uri
import android.os.SystemClock
import org.json.JSONArray
import org.json.JSONObject
import java.util.UUID

internal data class Job(val key:String,val name:String,val size:Long,val from:Uri?,val date:Long,
                        val bytes:Long=0,val state:String="传输中",val elapsed:Long=0,val saved:Uri?=null){
    val active get()=state=="传输中" || state=="取消中"
    val progress get()=if(size>0)(100.0*bytes/size).toInt().coerceIn(0,100) else 0
    fun summary():String{
        fun fmt(n:Long)=if(n>=1048576)"%.1f MB".format(n/1048576.0) else if(n>=1024)"%.1f KB".format(n/1024.0) else "$n B"
        val total=fmt(bytes)+(if(size>=0)" / "+fmt(size) else "")
        val speed=bytes*1000/maxOf(100L,elapsed)
        return if(!active || speed<=0)total else total+" · "+fmt(speed)+"/s"+
            if(size>bytes)" · 约 "+(1+(size-bytes-1)/speed)+" 秒" else ""
    }
}
internal object FileLog {
    private val rows=mutableListOf<Job>()
    private var loaded=false
    private val starts=mutableMapOf<String,Long>()
    private fun load(c:Context){
        if(loaded)return
        loaded=true
        runCatching{
            val a=JSONArray(c.settings.getString("fileLog","[]"))
            for(i in 0 until a.length()){
                val o=a.getJSONObject(i)
                val uri=o.optString("source").takeIf{it.startsWith("content:") || it.startsWith("lanclip:")}?.let{Uri.parse(it)}
                val j=Job(o.getString("id"),o.getString("name"),o.getLong("size"),uri,o.getLong("date"),o.getLong("bytes"),o.getString("state"),saved=o.optString("saved").takeIf{it.startsWith("content://media/")}?.let{Uri.parse(it)})
                rows.add(if(j.active)j.copy(state="已中断") else j)
            }
        }
    }
    private fun save(c:Context){
        val a=JSONArray()
        for(r in rows)a.put(JSONObject().put("id",r.key).put("name",r.name).put("size",r.size)
            .put("date",r.date).put("source",r.from?.toString().orEmpty()).put("bytes",r.bytes).put("state",r.state).put("saved",r.saved?.toString().orEmpty()))
        c.settings.edit().putString("fileLog",a.toString()).apply()
    }
    @Synchronized fun all(c:Context):List<Job>{load(c);return rows.toList()}
    @Synchronized fun clear(c:Context){load(c);rows.removeAll{!it.active};save(c)}
    @Synchronized fun begin(c:Context,name:String,size:Long,source:Uri?=null,ticket:String?=null):String{
        load(c)
        val id=ticket?:UUID.randomUUID().toString()
        rows.removeAll{it.key==id}
        starts[id]=SystemClock.elapsedRealtime()
        rows.add(0,Job(id,name,size,source,System.currentTimeMillis()))
        while(rows.size>50)rows.removeAt(rows.indexOfLast{!it.active})
        save(c)
        return id
    }
    @Synchronized fun cancelled(id:String)=rows.any{it.key==id && it.state=="取消中"}
    @Synchronized fun update(c:Context,id:String,bytes:Long?=null,state:String?=null,saved:Uri?=null){
        val i=rows.indexOfFirst{it.key==id && it.active}
        if(i<0)return
        val r=rows[i]
        rows[i]=r.copy(saved=saved?:r.saved,bytes=bytes?:r.bytes,state=state?:r.state,elapsed=SystemClock.elapsedRealtime()-(starts[id]?:0))
        if(!rows[i].active){starts.remove(id);save(c)}
    }
}
