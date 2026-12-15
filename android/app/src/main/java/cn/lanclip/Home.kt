package cn.lanclip

import android.Manifest
import android.app.*
import android.content.*
import android.content.pm.PackageManager.PERMISSION_GRANTED
import android.graphics.Color
import android.graphics.drawable.Icon
import android.graphics.drawable.GradientDrawable
import android.os.*
import android.service.quicksettings.TileService
import android.view.*
import android.widget.*
import androidx.core.content.FileProvider
import rikka.shizuku.Shizuku
import java.io.File

fun Context.toast(t:String)=Toast.makeText(this,t,Toast.LENGTH_SHORT).show()
fun Context.sendCurrent(){
    val service=Sync.active
    if(service?.ready()!=true){ toast("请先连接电脑");return }
    val data=getSystemService(ClipboardManager::class.java).primaryClip
    val text=data?.takeIf{it.itemCount>0}?.getItemAt(0)?.text?.toString()
    toast(when {
        text.isNullOrEmpty()->"剪贴板没有文字"
        data.description.sensitive()->"已跳过标为敏感的内容"
        service.sendText(text)->"已发往电脑"
        else->"未发送，请检查连接或文字长度"
    })
}
class Quick:Activity(){
    override fun onWindowFocusChanged(focus:Boolean){
        super.onWindowFocusChanged(focus)
        if(focus && !isFinishing){sendCurrent();finish()}
    }
}
class Tile:TileService(){
    @Suppress("DEPRECATION")
    override fun onClick(){
        val i=Intent(this,Quick::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        if(Build.VERSION.SDK_INT>=34)startActivityAndCollapse(PendingIntent.getActivity(this,2,i,PendingIntent.FLAG_IMMUTABLE))
        else startActivityAndCollapse(i)
    }
}
class Home:Activity(){
    private lateinit var column:LinearLayout
    private lateinit var state:TextView
    private lateinit var action:Button
    private lateinit var shots:Switch
    private lateinit var albums:Button
    private lateinit var auto:Switch
    private lateinit var pair:Button
    private val handler=Handler(Looper.getMainLooper())
    private val tick=object:Runnable{
        override fun run(){
            val s=Sync.active
            state.text=if(s!=null) s.status()+"\n"+s.lastEvent
                else if(settings.contains("pin")) "同步已停止" else "还未配对\n电脑打开随贴，点击「配对手机」"
            action.text=if(s==null)"开始同步" else "停止同步"
            action.isEnabled=settings.contains("pin")
            pair.text=if(settings.contains("pin"))"管理已配对的电脑" else "扫码配对"
            handler.postDelayed(this,900)
        }
    }
    private fun dp(v:Int)=(resources.displayMetrics.density*v).toInt()
    private fun shape(color:String)=GradientDrawable().apply{setColor(Color.parseColor(color));cornerRadius=dp(14).toFloat()}
    private fun <T:View> put(v:T):T{
        column.addView(v,LinearLayout.LayoutParams(-1,-2).apply{bottomMargin=dp(10)})
        return v
    }
    private fun label(t:String,size:Int=14)=put(TextView(this).apply{
        text=t;textSize=size.toFloat();setTextColor(Color.parseColor("#263B58"));setLineSpacing(dp(4).toFloat(),1f)
    })
    private fun button(t:String,blue:Boolean=false,f:()->Unit)=put(Button(this).apply{
        text=t;isAllCaps=false;textSize=15f
        setTextColor(Color.parseColor(if(blue)"#FFFFFF" else "#235DC1"))
        background=shape(if(blue)"#235DC1" else "#FFFFFF")
        setOnClickListener{f()}
    })
    private fun option(t:String,k:String,f:(Boolean)->Unit)=put(Switch(this).apply{
        text=t;textSize=15f;setTextColor(Color.parseColor("#192846"))
        background=shape("#FFFFFF");setPadding(dp(14),dp(12),dp(14),dp(12))
        isChecked=settings.getBoolean(k,false)
        setOnClickListener{f(isChecked)}
    })
    private val permission=Shizuku.OnRequestPermissionResultListener{code,grant->
        if(code==19){
            auto.isChecked=grant==PERMISSION_GRANTED
            settings.edit().putBoolean("auto",auto.isChecked).apply()
        }
    }
    override fun onCreate(saved:Bundle?){
        super.onCreate(saved)
        column=LinearLayout(this).apply{orientation=LinearLayout.VERTICAL}
        val scroll=ScrollView(this).apply{
            addView(column)
            setOnApplyWindowInsetsListener{v,i->
                val sys=i.getInsets(WindowInsets.Type.systemBars())
                v.setPadding(dp(20),sys.top+dp(16),dp(20),sys.bottom+dp(12));i
            }
        }
        setContentView(scroll)
        label("随贴",30)
        state=label("",16).apply{
            background=shape("#DEEBFF");setPadding(dp(16),dp(14),dp(16),dp(14))
        }
        pair=button("扫码配对",true){
            if(settings.contains("pin")) manage()
            else if(checkSelfPermission(Manifest.permission.CAMERA)==PERMISSION_GRANTED)scan()
            else requestPermissions(arrayOf(Manifest.permission.CAMERA),1)
        }
        action=button("开始同步"){if(Sync.active==null)start() else stop()}
        label("文件互传",18)
        button("选择文件发到电脑"){
            @Suppress("DEPRECATION")
            startActivityForResult(Intent(Intent.ACTION_OPEN_DOCUMENT).apply{
                addCategory(Intent.CATEGORY_OPENABLE);type="*/*"
                putExtra(Intent.EXTRA_ALLOW_MULTIPLE,true)
            },10)
        }
        label("也可以从其他应用分享给随贴。接收的文件保存在「下载 / 随贴」。")
        label("自动发送图片",18)
        shots=option("自动发送新截图","shots"){enabled->
            if(enabled && checkSelfPermission(Manifest.permission.READ_MEDIA_IMAGES)!=PERMISSION_GRANTED){
                shots.isChecked=false;askPhotos(2)
            }else settings.edit().putBoolean("shots",enabled).apply()
        }
        albums=button("选择同步相册"){if(canReadImages())chooseAlbums() else askPhotos(4)}
        label("仅发送连接后新保存的图片，不补发旧图。相册按目录单独勾选，不含子目录。")
        label("发送文字",18)
        button("发送当前剪贴板文字"){sendCurrent()}
        button("添加「发送到电脑」到控制中心"){addTile()}
        label("复制后点快捷按钮或通知里的「发送剪贴板」，无需 Shizuku。")
        auto=option("自动发送复制的文字","auto"){enabled->
            if(!enabled)settings.edit().putBoolean("auto",false).apply()
            else runCatching{
                if(!Shizuku.pingBinder()){auto.isChecked=false;toast("请先启动 Shizuku")}
                else if(Shizuku.checkSelfPermission()==PERMISSION_GRANTED)settings.edit().putBoolean("auto",true).apply()
                else {auto.isChecked=false;Shizuku.requestPermission(19)}
            }.onFailure{auto.isChecked=false;toast("请检查 Shizuku")}
        }
        label("自动读取需授权 Shizuku。复制的密码等隐私内容也可能被同步，敏感操作前请停止同步。")
        label("电脑发来的图片",18)
        button("分享最近收到的图片"){
            val file=File(cacheDir,"received/"+settings.getString("latest",""))
            if(!file.isFile)toast("暂无图片") else{
                val uri=FileProvider.getUriForFile(this,"$packageName.images",file)
                startActivity(Intent.createChooser(Intent(Intent.ACTION_SEND).apply{
                    type="image/png";putExtra(Intent.EXTRA_STREAM,uri);addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
                },"分享图片"))
            }
        }
        label("同一 Wi-Fi 或手机热点下使用。停止同步后不会开机自动连接。")
        Shizuku.addRequestPermissionResultListener(permission)
    }
    private fun addTile(){
        val tip="可在控制中心点编辑，添加「发送到电脑」"
        runCatching{
            getSystemService(StatusBarManager::class.java).requestAddTileService(
                ComponentName(this,Tile::class.java),"发送到电脑",Icon.createWithResource(this,R.drawable.ic_clip),mainExecutor
            ){result->toast(when(result){
                StatusBarManager.TILE_ADD_REQUEST_RESULT_TILE_ADDED->"已添加到控制中心"
                StatusBarManager.TILE_ADD_REQUEST_RESULT_TILE_ALREADY_ADDED->"按钮已经在控制中心"
                else->tip
            })}
        }.onFailure{toast(tip)}
    }
    private fun askPhotos(code:Int){
        val perms=mutableListOf(Manifest.permission.READ_MEDIA_IMAGES)
        if(Build.VERSION.SDK_INT>=34)perms.add(Manifest.permission.READ_MEDIA_VISUAL_USER_SELECTED)
        requestPermissions(perms.toTypedArray(),code)
    }
    private fun refreshAlbums(){
        val count=selectedAlbums().size
        albums.text=when{
            count==0->"选择同步相册"
            !canReadImages()->"已选 $count 个相册 · 需照片权限"
            else->"选择同步相册 · 已选 $count 个"
        }
    }
    private fun chooseAlbums(){
        albums.isEnabled=false;albums.text="正在读取相册目录…"
        Thread({
            val result=runCatching{albumPaths()}
            runOnUiThread{
                if(isFinishing || isDestroyed)return@runOnUiThread
                albums.isEnabled=true;refreshAlbums()
                val paths=result.getOrNull()
                if(paths==null){toast("无法读取相册，请检查照片权限");return@runOnUiThread}
                if(paths.isEmpty()){toast("暂未发现其他相册，请先保存一张图片");return@runOnUiThread}
                val selected=selectedAlbums().toMutableSet()
                val checked=BooleanArray(paths.size){paths[it] in selected}
                AlertDialog.Builder(this).setTitle("只发送勾选目录中的新图")
                    .setMultiChoiceItems(paths.toTypedArray(),checked){_,i,on->
                        if(on)selected.add(paths[i]) else selected.remove(paths[i])
                    }.setNegativeButton("取消",null)
                    .setPositiveButton("保存"){_,_->
                        settings.edit().putStringSet("albums",selected.toSet()).apply();refreshAlbums()
                    }.show()
            }
        },"album-list").start()
    }
    private fun start(){
        if(checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS)!=PERMISSION_GRANTED)
            requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS),3)
        settings.edit().putBoolean("on",true).apply()
        startForegroundService(Intent(this,Sync::class.java))
    }
    private fun stop(){
        settings.edit().putBoolean("on",false).apply()
        stopService(Intent(this,Sync::class.java))
    }
    private fun manage(){
        val edit=EditText(this).apply{setText(settings.getString("ip",""));hint="电脑局域网 IPv4"}
        AlertDialog.Builder(this).setTitle("电脑地址").setMessage("网络变更后若无法自动重连，填写电脑「设备」中显示的新地址。重新配对前请在两端解除旧配对。")
            .setView(edit).setPositiveButton("保存"){_,_->
                val addr=edit.text.toString().trim()
                if(!local(addr))toast("请输入局域网 IPv4 地址") else {
                    stop();settings.edit().putString("ip",addr).apply()
                    handler.postDelayed({if(!isFinishing && settings.contains("pin"))start()},600)
                }
            }.setNeutralButton("解除配对"){_,_->
                stop();settings.edit().clear().apply();auto.isChecked=false;shots.isChecked=false;refreshAlbums()
                File(cacheDir,"received").listFiles()?.forEach{it.delete()}
            }.setNegativeButton("取消",null).show()
    }
    @Suppress("DEPRECATION")
    private fun scan()=startActivityForResult(Intent(this,Scan::class.java),9)
    @Deprecated("platform result")
    override fun onActivityResult(code:Int,result:Int,data:Intent?){
        super.onActivityResult(code,result,data)
        if(code==10 && result==RESULT_OK && data!=null){
            val uris=buildList{
                data.data?.let{add(it)}
                data.clipData?.let{clip->for(i in 0 until clip.itemCount)clip.getItemAt(i).uri?.let{add(it)}}
            }.distinct()
            val service=Sync.active
            if(service==null)toast("请先连接电脑")
            else if(uris.isNotEmpty())service.sendFiles(uris){toast(it)}?.let{toast(it)}
        }
        if(code==9 && result==RESULT_OK){
            val fields=data?.getStringExtra("qr")?.split('|')?:return
            if(fields.size!=4 || fields[0]!="LC1" || !local(fields[1]) || !fields[2].matches(Regex("[A-F0-9]{64}")) || !fields[3].matches(Regex("[a-zA-Z0-9+/]{43}="))){
                toast("请扫描随贴电脑端的配对码");return
            }
            settings.edit().putString("ip",fields[1]).putString("pin",fields[2]).putString("invite",fields[3]).apply()
            start()
        }
    }
    override fun onRequestPermissionsResult(code:Int,permissions:Array<out String>,grants:IntArray){
        super.onRequestPermissionsResult(code,permissions,grants)
        val ok=grants.firstOrNull()==PERMISSION_GRANTED
        if(code==1 && ok)scan()
        if(code==2 || code==4){
            if(!canReadImages()){toast("自动识别新图片需要在系统设置中允许访问所有照片");return}
            if(code==4)chooseAlbums()
            else {shots.isChecked=true;settings.edit().putBoolean("shots",true).apply()}
        }
    }
    override fun onResume(){super.onResume();if(albums.isEnabled)refreshAlbums();tick.run()}
    override fun onPause(){handler.removeCallbacks(tick);super.onPause()}
    override fun onDestroy(){Shizuku.removeRequestPermissionResultListener(permission);super.onDestroy()}
}
