package cn.lanclip

import android.net.Uri
import android.net.Network
import android.net.ConnectivityManager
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
    @Volatile private var configured=-1L
    private val albums=Albums(this,{bytes,item->configured==revision.get() && active===this && deliver(bytes,source=item)},{lastEvent=it})
    private val transfers=lazy{Transfers(this,{wire.filesReady && wire.send(it)},{lastEvent=it})}
    private val preferences=SharedPreferences.OnSharedPreferenceChangeListener{_,key->
        if(key==null || key=="shots" || key=="albums" || key=="catchup"){
            Outbox.remove(this)
            resetAlbums()
        }
    }
    private fun resetAlbums(collect:Boolean=false){
        val rev=revision.incrementAndGet()
        if(!worker.isShutdown)runCatching{worker.execute{
            runCatching{
                if(collect && settings.getBoolean("catchup",false))runCatching{albums.scan(true)}
                albums.reset();configured=rev
            }.onFailure{lastEvent="请检查相册访问权限"}
        }}
    }
    private val observer=object:ContentObserver(main){
        override fun onChange(selfChange:Boolean){
            if(!worker.isShutdown && (wire.ready || settings.getBoolean("catchup",false)) && scheduled.compareAndSet(false,true))worker.schedule({
                scheduled.set(false)
                if(configured==revision.get() && (wire.ready || settings.getBoolean("catchup",false)))runCatching{albums.scan(!wire.ready)}.onFailure{lastEvent="无法读取相册，请检查照片权限"}
            },400,TimeUnit.MILLISECONDS)
        }
    }
    @Volatile var lastEvent="只处理连接期间的新内容"
    @Volatile private var helper="手动发送"
    @Volatile private var receivedText:String?=null
    @Volatile private var reader:IReader?=null
    @Volatile private var firstRead=true
    private var lastTry=0L
    private var lastNotice=""
    private val network=object:ConnectivityManager.NetworkCallback(){
        override fun onAvailable(network:Network){if(active===this@Sync)wire.retryNow()}
    }
    fun reconnect(){wire.retryNow()}
    private val sequence=AtomicLong()
    private val uploading=java.util.concurrent.ConcurrentHashMap.newKeySet<String>()
    private fun privateCode(text:String)=settings.getBoolean("filterCodes",true) && text.length<=500 &&
        Regex("""^\s*\d{4,8}\s*$|(?:验证码|校验码|动态码|OTP|verification code)\D{0,16}\d{4,8}(?!\d)|(?<!\d)\d{4,8}\D{0,16}(?:验证码|OTP|verification code)""",RegexOption.IGNORE_CASE).containsMatchIn(text)
    private fun deliver(frame:ByteArray,missed:Missed?=null,source:Missed?=null):Boolean{
        if(active!==this || frame.size !in 2..LIMIT+1)return false
        if(frame[0].toInt()==1 && privateCode(String(frame,1,frame.size-1))){lastEvent="已跳过疑似验证码";return false}
        if(missed!=null && !uploading.add(missed.key))return false
        val rev=revision.get()
        val track=source!=null && settings.getBoolean("catchup",false) && wire.supportsReceipts()
        val order=sequence.incrementAndGet()
        val type=if(frame[0].toInt()==1)"文字" else "图片"
        lastEvent="$type · 等待电脑确认"
        val queued=wire.deliver(frame){ok->
            if(missed!=null){
                if(ok==true)Outbox.remove(this,missed)
                uploading.remove(missed.key)
            }
            if(ok!=true && track && rev==revision.get() && active===this)Outbox.add(this,source)
            if(order==sequence.get() && active===this)lastEvent=when(ok){
                true->"$type · 电脑已写入剪贴板"
                false->"$type · 电脑写入失败，请重试"
                null->"$type · 未收到确认，请在电脑核对"
            }
        }
        if(queued)ClipShelf.record(this,frame,false) else{
            if(missed!=null)uploading.remove(missed.key)
            lastEvent="未发送，请检查连接"
        }
        return queued
    }
    internal fun resend(item:Missed,done:(String)->Unit){
        if(worker.isShutdown){done("请先连接电脑");return}
        worker.execute{
            val result=runCatching{
                if(!Outbox.allowed(this,item))return@runCatching "图片已变更或权限不足"
                val bytes=albums.readImage(item.uri,contentResolver.getType(item.uri))
                if(Outbox.allowed(this,item) && deliver(bytes,item))"已提交，确认后移出待补传" else "请检查连接或相册设置"
            }.getOrDefault("图片超过限制或已无法读取")
            main.post{done(result)}
        }
    }
    fun resend(frame:ByteArray)=deliver(frame)
    fun markCopied(text:String){receivedText=text}
    private val scheduled=java.util.concurrent.atomic.AtomicBoolean()

    private val args by lazy {
        Shizuku.UserServiceArgs(ComponentName(this,Reader::class.java))
            .processNameSuffix("reader").daemon(false).debuggable(false).version(2)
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
        var hadSession=false
        wire.connected={hadSession=true;resetAlbums(true)}
        wire.disconnected={Station.reset();if(active===this && hadSession){hadSession=false;resetAlbums(true)};if(transfers.isInitialized())transfers.value.disconnect()}
        active=this
        resetAlbums()
        runCatching{getSystemService(ConnectivityManager::class.java).registerDefaultNetworkCallback(network)}
        wire.discover()
        runCatching{contentResolver.registerContentObserver(media,true,observer)}
        worker.scheduleWithFixedDelay({
            runCatching{
                val now=SystemClock.elapsedRealtime()
                wire.expire();wire.connect()
                Station.pump(this,wire,transfers.value)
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
        if(!settings.getBoolean("auto",false) || !wire.ready){
            helper="文字手动发送"
            if(bound)detach()
            firstRead=true
            return
        }
        runCatching{
            if(!Shizuku.pingBinder()){
                if(bound)detach()
                helper="Shizuku 未启动 · 可手动发送"
                return
            }
            if(Shizuku.checkSelfPermission()!=PERMISSION_GRANTED){
                if(bound)detach()
                helper="请在 Shizuku 授权随贴"
                return
            }
            val r=reader
            if(r==null){
                if(now-lastTry>6000){
                    lastTry=now;bound=true;Shizuku.bindUserService(args,binding)
                }
                helper="正在连接 Shizuku";return
            }
            val text=r.readText()
            if(text=="\u0000ERROR"){firstRead=false;helper="读取失败 · 请重新复制或手动发送";return}
            helper="文字自动同步已开启"
            if(firstRead){firstRead=false;return}
            if(text.isNotEmpty() && text!=receivedText && !getSystemService(KeyguardManager::class.java).isDeviceLocked){
                receivedText=null
                sendText(text)
            }
        }.onFailure {reader=null;helper="Shizuku 已断开 · 可手动发送"}
    }
    fun sendText(t:String)=t.isNotBlank() && deliver(byteArrayOf(1)+t.toByteArray())
    fun cancelFile(id:String){if(transfers.isInitialized())transfers.value.cancel(id)}
    fun fetch(id:String)=wire.pcVersion.isNotEmpty() && wire.send(byteArrayOf(12)+id.toByteArray())
    fun version()=if(wire.ready)wire.pcVersion.ifEmpty{"旧版"} else "未连接"
    fun sendFiles(uris:List<Uri>,offer:Boolean=false,done:(String)->Unit):String?{
        if(settings.getString("pin","").isNullOrBlank())return "请先配对电脑"
        Station.stage(this,uris,offer){msg->main.post{lastEvent=msg;done(msg)}}
        return null
    }
    private fun incoming(frame:ByteArray):Boolean{
        if(active!==this)return false
        if(frame[0].toInt() in 11..12 && wire.pcVersion.isNotEmpty()){Station.receive(this,frame);return false}
        if(frame[0].toInt() in 3..7 || frame[0].toInt()==10 && wire.pcVersion.isNotEmpty()){
            if(wire.filesReady)transfers.value.handle(frame)
            return false
        }
        return runCatching{
            var latest:String?=null
            val clip=when(frame[0].toInt()){
                1->{
                    val text=String(frame,1,frame.size-1,Charsets.UTF_8)
                    if(privateCode(text))return false
                    receivedText=text
                    ClipData.newPlainText("随贴",text)
                }
                2->ClipShelf.imageClip(this,frame).also{latest=it.second}.first
                else->return false
            }
            if(active!==this)return false
            getSystemService(ClipboardManager::class.java).setPrimaryClip(clip)
            latest?.let{ClipShelf.placed(this,it)}
            ClipShelf.record(this,frame,true)
            lastEvent=if(frame[0].toInt()==1)"电脑文字已复制" else "电脑图片已收到，可粘贴或分享"
            true
        }.onFailure {lastEvent="接收失败，请重试"}.getOrDefault(false)
    }
    override fun onDestroy(){
        settings.unregisterOnSharedPreferenceChangeListener(preferences)
        active=null;worker.shutdownNow();wire.close()
        runCatching{getSystemService(ConnectivityManager::class.java).unregisterNetworkCallback(network)}
        runCatching{contentResolver.unregisterContentObserver(observer)}
        detach();super.onDestroy()
    }
}
