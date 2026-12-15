package cn.lanclip

import android.net.Uri
import android.app.*
import android.content.*
import android.database.ContentObserver
import android.os.*
import android.provider.MediaStore
import android.content.pm.PackageManager.PERMISSION_GRANTED
import androidx.core.content.FileProvider
import java.io.File
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicLong
import java.util.concurrent.TimeUnit
import rikka.shizuku.Shizuku

class Boot:BroadcastReceiver(){
    override fun onReceive(context:Context,intent:Intent){
        if(intent.action==Intent.ACTION_BOOT_COMPLETED && context.settings.getBoolean("on",false)){
            runCatching { context.startForegroundService(Intent(context,Sync::class.java)) }
        }
    }
}

class Sync:Service(){
    companion object {
        @Volatile var active:Sync?=null
    }
    private val main=Handler(Looper.getMainLooper())
    private val worker=Executors.newSingleThreadScheduledExecutor()
    private lateinit var wire:Wire
    private val media=MediaStore.Images.Media.EXTERNAL_CONTENT_URI
    private val revision=AtomicLong()
    private var configured=-1L
    private val albums=Albums(this,{bytes->configured==revision.get() && active===this && wire.send(bytes)},{lastEvent=it})
    private val transfers=lazy{Transfers(this,{wire.filesReady && wire.send(it)},{lastEvent=it})}
    private val preferences=SharedPreferences.OnSharedPreferenceChangeListener{_,key->
        if(key==null || key=="shots" || key=="albums")resetAlbums()
    }
    private fun resetAlbums(){
        val rev=revision.incrementAndGet()
        if(!worker.isShutdown)runCatching{worker.execute{
            runCatching{albums.reset();configured=rev}.onFailure{lastEvent="请检查相册访问权限"}
        }}
    }
    private val observer=object:ContentObserver(main){
        override fun onChange(selfChange:Boolean){
            if(!worker.isShutdown && wire.ready && scheduled.compareAndSet(false,true))worker.schedule({
                scheduled.set(false)
                if(configured==revision.get() && wire.ready)runCatching{albums.scan()}.onFailure{lastEvent="无法读取相册，请检查照片权限"}
            },400,TimeUnit.MILLISECONDS)
        }
    }
    @Volatile var lastEvent="只处理连接期间的新内容"
    @Volatile private var helper="手动发送"
    @Volatile private var receivedText:String?=null
    @Volatile private var reader:IReader?=null
    private var firstRead=true
    private var lastTry=0L
    private var lastNotice=""
    private var nextDial=0L
    private val scheduled=java.util.concurrent.atomic.AtomicBoolean()

    private val args by lazy {
        Shizuku.UserServiceArgs(ComponentName(this,Reader::class.java))
            .processNameSuffix("reader").daemon(false).debuggable(false).version(1)
    }
    private val binding=object:ServiceConnection{
        override fun onServiceConnected(n:ComponentName,b:IBinder){
            firstRead=true;reader=IReader.Stub.asInterface(b)
        }
        override fun onServiceDisconnected(n:ComponentName){ reader=null }
    }
    private var bound=false
    private fun detach(){
        if(bound)runCatching{Shizuku.unbindUserService(args,binding,true)}
        bound=false;reader=null
    }
    fun status()=wire.status+"\n"+helper
    fun ready()=wire.ready
    override fun onBind(i:Intent):IBinder?=null
    override fun onCreate(){
        super.onCreate()
        val nm=getSystemService(NotificationManager::class.java)
        nm.createNotificationChannel(NotificationChannel("link","同步状态",NotificationManager.IMPORTANCE_LOW))
        startForeground(17,notice("准备连接"))
        wire=Wire(this,::incoming)
        settings.registerOnSharedPreferenceChangeListener(preferences)
        wire.connected={resetAlbums()}
        wire.disconnected={revision.incrementAndGet();if(transfers.isInitialized())transfers.value.disconnect()}
        active=this
        wire.discover()
        runCatching{contentResolver.registerContentObserver(media,true,observer)}
        worker.scheduleWithFixedDelay({
            runCatching{
                val now=SystemClock.elapsedRealtime()
                if(now>=nextDial){wire.connect();nextDial=now+4000}
                checkReader(now)
                val label=status().replace("\n","  ·  ")
                if(lastNotice!=label){nm.notify(17,notice(label));lastNotice=label}
            }
        },0,800,TimeUnit.MILLISECONDS)
    }
    override fun onStartCommand(i:Intent?,flags:Int,startId:Int):Int{
        if(!settings.getBoolean("on",false))stopSelf()
        return START_STICKY
    }
    private fun notice(info:String):Notification{
        fun open(cls:Class<*>)=PendingIntent.getActivity(this,0,Intent(this,cls),PendingIntent.FLAG_IMMUTABLE)
        return Notification.Builder(this,"link").setSmallIcon(R.drawable.ic_clip)
            .setContentTitle("随贴").setContentText(info).setOngoing(true)
            .setContentIntent(open(Home::class.java))
            .addAction(Notification.Action.Builder(null,"发送剪贴板",open(Quick::class.java)).build()).build()
    }
    private fun checkReader(now:Long){
        helper="文字手动发送"
        if(!settings.getBoolean("auto",false) || !wire.ready){
            if(bound)detach()
            firstRead=true
            return
        }
        runCatching{
            if(!Shizuku.pingBinder() || Shizuku.checkSelfPermission()!=PERMISSION_GRANTED){
                helper="Shizuku 不可用 · 可手动发送"
                reader=null;return
            }
            val r=reader
            if(r==null){
                if(now-lastTry>6000){
                    lastTry=now;bound=true;Shizuku.bindUserService(args,binding)
                }
                helper="正在连接 Shizuku";return
            }
            val text=r.readText()
            if(text=="\u0000ERROR"){helper="读取受限 · 请手动发送";return}
            helper="文字自动同步已开启"
            if(firstRead){firstRead=false;return}
            if(text.isNotEmpty() && text!=receivedText && !getSystemService(KeyguardManager::class.java).isDeviceLocked){
                receivedText=null
                if(!text.trim().matches(Regex("[0-9]{4,8}")) && sendText(text))lastEvent="已发送文字"
            }
        }.onFailure {reader=null;helper="Shizuku 已断开 · 可手动发送"}
    }
    fun sendText(t:String)=wire.send(byteArrayOf(1)+t.toByteArray())
    fun sendFiles(uris:List<Uri>,done:(String)->Unit):String?{
        if(!wire.ready)return "请先连接电脑"
        if(!wire.filesReady)return "请先启动 1.1 版电脑端"
        if(!transfers.value.start(uris){msg->main.post{done(msg)}})return "已有文件正在发送"
        lastEvent="正在准备发送文件"
        return null
    }
    private fun incoming(frame:ByteArray){
        if(active!==this)return
        if(frame[0].toInt() in 3..7){
            if(wire.filesReady)transfers.value.handle(frame)
            return
        }
        runCatching{
            val clip=when(frame[0].toInt()){
                1->{
                    val text=String(frame,1,frame.size-1,Charsets.UTF_8)
                    receivedText=text
                    ClipData.newPlainText("随贴",text)
                }
                2->{
                    val dir=File(cacheDir,"received").apply{mkdirs()}
                    val file=File(dir,"clip-${System.currentTimeMillis()}.png")
                    file.outputStream().use{it.write(frame,1,frame.size-1)}
                    dir.listFiles()?.sortedByDescending{it.lastModified()}?.drop(5)?.forEach{it.delete()}
                    val uri=FileProvider.getUriForFile(this,"$packageName.images",file)
                    settings.edit().putString("latest",file.name).apply()
                    ClipData.newUri(contentResolver,"随贴",uri)
                }
                else->return
            }
            if(active===this)getSystemService(ClipboardManager::class.java).setPrimaryClip(clip)
            lastEvent=if(frame[0].toInt()==1)"电脑文字已复制" else "电脑图片已收到，可粘贴或分享"
        }.onFailure {lastEvent="接收失败，请重试"}
    }
    override fun onDestroy(){
        settings.unregisterOnSharedPreferenceChangeListener(preferences)
        active=null;worker.shutdownNow();wire.close()
        runCatching{contentResolver.unregisterContentObserver(observer)}
        detach();super.onDestroy()
    }
}
