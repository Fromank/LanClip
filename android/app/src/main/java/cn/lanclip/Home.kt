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
        service.sendText(text)->"已提交，请在首页查看回执"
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
    private lateinit var albums:TextView
    private lateinit var auto:Switch
    private lateinit var pair:Button
    private val handler=Handler(Looper.getMainLooper())
    private lateinit var details:TextView
    private lateinit var last:TextView
    private lateinit var reader:TextView
    private lateinit var dot:View
    private lateinit var missed:TextView
    private lateinit var catchup:Switch
    private lateinit var keep:Switch
    private var lastReady:Boolean?=null
    private fun TextView.display(value:String){
        if(text.toString()!=value)text=value
    }
    private val tick=object:Runnable{
        override fun run(){
            val s=Sync.active
            val paired=settings.contains("pin")
            val ready=s?.ready()==true
            val status=s?.status().orEmpty()
            val summary=status.substringBefore('\n')
            val expired=summary.startsWith("配对失效")
            state.display(when{
                !paired->"连接你的电脑"
                s==null->"同步已停止"
                ready->"电脑已连接"
                expired->"配对失效"
                else->summary.substringBefore("  ·")
            })
            details.display(when{
                !paired->"在电脑端点击「配对手机」"
                expired->"在电脑解除配对后重新扫码"
                else->summary.substringAfter("·",settings.getString("ip","").orEmpty()).trim()
            })
            if(lastReady!=ready){
                dot.background=shape(if(ready)"#67F7C3" else "#CCD9FF")
                lastReady=ready
            }
            last.display(if(s!=null && !ready && !expired)"正在自动重连 · 点此立即重试" else s?.lastEvent.orEmpty())
            val count=settings.getStringSet("missed",null)?.size?:0
            missed.display(if(count==0)"待补传" else "待补传 $count")
            last.visibility=if(s==null)View.GONE else View.VISIBLE
            reader.display(if(auto.isChecked && s!=null)status.substringAfter('\n',"需 Shizuku 授权") else "需 Shizuku 授权")
            action.visibility=if(paired)View.VISIBLE else View.GONE
            action.display(if(s==null)"开始同步" else "停止同步")
            pair.display(if(paired)"设备管理" else "扫码配对")
            handler.postDelayed(this,900)
        }
    }
    private fun dp(v:Int)=(resources.displayMetrics.density*v).toInt()
    private fun shape(color:String,r:Int=14)=GradientDrawable().apply{setColor(Color.parseColor(color));cornerRadius=dp(r).toFloat()}
    private fun View.pad(x:Int,y:Int=x)=setPadding(dp(x),dp(y),dp(x),dp(y))
    private fun box(row:Boolean=false)=LinearLayout(this).apply{
        orientation=if(row)LinearLayout.HORIZONTAL else LinearLayout.VERTICAL
        if(row)gravity=Gravity.CENTER_VERTICAL
    }
    private fun LinearLayout.place(v:View,w:Int=-1,h:Int=-2,weight:Float=0f,top:Int=0,left:Int=0){
        addView(v,LinearLayout.LayoutParams(if(w>0)dp(w) else w,if(h>0)dp(h) else h,weight).apply{
            topMargin=dp(top);leftMargin=dp(left)
        })
    }
    private fun txt(value:String,size:Int,color:String="#192846",bold:Boolean=false)=TextView(this).apply{
        text=value;textSize=size.toFloat();setTextColor(Color.parseColor(color))
        if(bold)setTypeface(android.graphics.Typeface.DEFAULT_BOLD)
    }
    private fun View.touch(f:()->Unit){
        foreground=android.graphics.drawable.RippleDrawable(android.content.res.ColorStateList.valueOf(0x20275AD1),null,shape("#FFFFFF"))
        isFocusable=true;setOnClickListener{f()}
    }
    private fun control(title:String,f:()->Unit)=Button(this).apply{
        text=title;textSize=14f;isAllCaps=false;minWidth=0;minimumWidth=0;minHeight=dp(48);stateListAnimator=null
        setTextColor(Color.parseColor("#24489D"));background=shape("#FFFFFF",14);pad(5,8);touch(f)
    }
    private fun section(title:String){
        column.place(txt(title,17,bold=true),top=20)
    }
    private fun glyph(res:Int)=ImageView(this).apply{setImageResource(res)}
    private fun LinearLayout.quick(res:Int,title:String,f:()->Unit){
        val item=box().apply{
            gravity=Gravity.CENTER;pad(2,12)
            place(glyph(res),41,41)
            place(txt(title,14,bold=true).apply{gravity=Gravity.CENTER},-2,top=5)
            touch(f)
        }
        if(childCount!=0)place(View(this@Home).apply{setBackgroundColor(0xFFE8EDF6.toInt())},1,40)
        place(item,0,-2,1f)
    }
    private fun LinearLayout.line(icon:Int,title:String,sub:TextView,end:View?=null,f:()->Unit){
        if(childCount>0)place(View(this@Home).apply{setBackgroundColor(0xFFEBEFF6.toInt())},h=1,left=60)
        val row=box(true).apply{
            minimumHeight=dp(66);pad(14,10)
            val (ink,tone)=when(icon){
                R.drawable.photo->"#087F70" to "#DBF6EF"
                R.drawable.clipboard->"#704BBB" to "#F0EAFE"
                R.drawable.grid->"#AA630D" to "#FFF2DA"
                else->"#2959CD" to "#E7EFFF"
            }
            place(glyph(icon).apply{setColorFilter(Color.parseColor(ink));background=shape(tone,11);pad(7)},35,35)
            val words=box().apply{place(txt(title,15,bold=true));place(sub,top=3)}
            place(words,0,-2,1f,left=11)
            if(end!=null)place(end,-2,left=6) else place(txt("›",24,"#8394AD"),-2,left=6)
            touch(f)
        }
        place(row)
    }
    private fun hint(value:String)=txt(value,12,"#576A85")
    private fun toggle(k:String,initial:Boolean=false,f:(Boolean)->Unit)=Switch(this).apply{
        minHeight=dp(48);minimumWidth=dp(48)
        trackDrawable=android.graphics.drawable.StateListDrawable().apply{
            fun rail(color:String)=shape(color,14).apply{setSize(dp(44),dp(26));setPadding(dp(3),0,dp(3),0)}
            addState(intArrayOf(android.R.attr.state_checked),rail("#315DDE"))
            addState(intArrayOf(),rail("#ADBBD1"))
        }
        thumbDrawable=android.graphics.drawable.LayerDrawable(arrayOf(shape("#FFFFFF",12))).apply{
            setLayerSize(0,dp(20),dp(20))
            setLayerGravity(0,Gravity.CENTER)
        }
        switchMinWidth=dp(44)
        isChecked=settings.getBoolean(k,initial)
        setOnClickListener{f(isChecked)}
    }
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
                val sys=i.getInsets(WindowInsets.Type.systemBars() or WindowInsets.Type.displayCutout())
                val side=maxOf(dp(16),(v.width-sys.left-sys.right-dp(540))/2)
                v.setPadding(sys.left+side,sys.top+dp(6),sys.right+side,sys.bottom+dp(18));i
            }
        }
        setContentView(scroll)
        val header=box(true)
        header.place(glyph(R.drawable.brand_mark),36,36)
        header.place(txt("随贴",23,bold=true),0,-2,1f,left=10)
        header.place(glyph(R.drawable.help_circle).apply{
            contentDescription="使用帮助";tooltipText="使用帮助";pad(11)
            touch{AlertDialog.Builder(this@Home).setTitle("使用随贴")
                .setMessage("让手机和电脑连接同一 Wi-Fi 或个人热点，扫描电脑上的配对码。\n\n从文件管理或相册分享给随贴，也可以发送文件。收到的文件保存在「下载 / 随贴」。\n\n手动发送文字无需 Shizuku。停止同步后不会随开机自动连接。")
                .setPositiveButton("知道了",null).show()}
        },48,48)
        column.place(header)
        val hero=FrameLayout(this).apply{
            background=shape("#25459B",22)
            clipToOutline=true
        }
        column.place(hero,top=10)
        val artWidth=if(resources.configuration.screenWidthDp<350)157 else 184
        hero.addView(glyph(R.drawable.horizon).apply{
            scaleType=ImageView.ScaleType.FIT_XY
        },FrameLayout.LayoutParams(dp(artWidth),dp(102),Gravity.TOP or Gravity.END))
        hero.addView(View(this).apply{
            background=GradientDrawable(GradientDrawable.Orientation.TOP_BOTTOM,intArrayOf(
                0x0025459B,0xFF25459B.toInt()))
        },FrameLayout.LayoutParams(-1,dp(22)).apply{topMargin=dp(80)})
        val panel=box().apply{pad(16,15)}
        hero.addView(panel,FrameLayout.LayoutParams(-1,-2))
        val info=box().apply{
            minimumHeight=dp(68)
            setPadding(0,0,dp(artWidth-58),0)
        }
        val status=box(true)
        dot=View(this)
        status.place(dot,8,8)
        state=txt("",19,"#FFFFFF",true)
        status.place(state,0,-2,1f,left=8)
        info.place(status)
        details=txt("",13,"#E4ECFF")
        info.place(details,top=5)
        panel.place(info)
        pair=control("扫码配对"){
            if(settings.contains("pin")) manage()
            else if(checkSelfPermission(Manifest.permission.CAMERA)==PERMISSION_GRANTED)scan()
            else requestPermissions(arrayOf(Manifest.permission.CAMERA),1)
        }
        action=control("开始同步"){if(Sync.active==null)start() else stop()}
        action.background=shape("#25FFFFFF",14).apply{setStroke(dp(1),0x55FFFFFF)};action.setTextColor(Color.WHITE)
        val buttons=box(true)
        buttons.place(pair,0,-2,1f);buttons.place(action,0,-2,1f,left=10)
        panel.place(buttons,top=6)
        last=txt("",12,"#EEF5FF")
        last.maxLines=2;last.ellipsize=android.text.TextUtils.TruncateAt.END
        last.setOnClickListener{Sync.active?.let{if(!it.ready()){it.reconnect();toast("正在重试连接")}}}
        panel.place(last,top=10)
        section("快捷操作")
        val quick=box(true).apply{background=shape("#FFFFFF",19)}
        column.place(quick,top=10)
        quick.quick(R.drawable.send_text,"发文字"){sendCurrent()}
        quick.quick(R.drawable.send_folder,"发文件"){
            @Suppress("DEPRECATION")
            startActivityForResult(Intent(Intent.ACTION_OPEN_DOCUMENT).apply{
                addCategory(Intent.CATEGORY_OPENABLE);type="*/*"
                putExtra(Intent.EXTRA_ALLOW_MULTIPLE,true)
            },10)
        }
        quick.quick(R.drawable.send_photo,"分享收图"){
            val file=File(cacheDir,"received/"+settings.getString("latest",""))
            if(!file.isFile)toast("暂无图片") else{
                val uri=FileProvider.getUriForFile(this,"$packageName.images",file)
                startActivity(Intent.createChooser(Intent(Intent.ACTION_SEND).apply{
                    type=contentResolver.getType(uri)?:"image/*";putExtra(Intent.EXTRA_STREAM,uri);addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
                },"分享图片"))
            }
        }
        val library=box(true)
        fun entry(title:String,page:Int)=control(title){
            startActivity(Intent(this,Desk::class.java).putExtra("tab",page))
        }
        library.place(entry("剪贴板",0),0,-2,1f)
        missed=entry("待补传",1)
        library.place(missed,0,-2,1f,left=7)
        library.place(entry("传输中心",2),0,-2,1f,left=7)
        column.place(library,top=9)
        section("同步设置")
        val options=box().apply{background=shape("#FFFFFF",18)}
        column.place(options,top=10)
        shots=toggle("shots"){enabled->
            if(enabled && checkSelfPermission(Manifest.permission.READ_MEDIA_IMAGES)!=PERMISSION_GRANTED){
                shots.isChecked=false;askPhotos(2)
            }else settings.edit().putBoolean("shots",enabled).apply()
        }
        shots.contentDescription="自动发送新截图"
        options.line(R.drawable.crop,"自动发送截图",hint("截图后在电脑粘贴"),shots){shots.performClick()}
        albums=hint("")
        options.line(R.drawable.photo,"同步相册",albums){
            if(albums.isEnabled){if(canReadImages())chooseAlbums() else askPhotos(4)}
        }
        auto=toggle("auto"){enabled->
            if(!enabled)settings.edit().putBoolean("auto",false).apply()
            else runCatching{
                if(!Shizuku.pingBinder()){auto.isChecked=false;toast("请先启动 Shizuku")}
                else if(Shizuku.checkSelfPermission()==PERMISSION_GRANTED)settings.edit().putBoolean("auto",true).apply()
                else {auto.isChecked=false;Shizuku.requestPermission(19)}
            }.onFailure{auto.isChecked=false;toast("请检查 Shizuku")}
        }
        auto.contentDescription="自动发送复制的文字"
        reader=hint("")
        options.line(R.drawable.clipboard,"自动发送文字",reader,auto){auto.performClick()}
        catchup=toggle("catchup"){enabled->
            settings.edit().putBoolean("catchup",enabled).apply()
            if(!enabled)Outbox.remove(this)
        }
        catchup.contentDescription="离线图片待补传"
        options.line(R.drawable.folder,"离线图片待补传",hint("仅记录已开启同步的目录，手动发送"),catchup){catchup.performClick()}
        keep=toggle("keepHistory",true){enabled->settings.edit().putBoolean("keepHistory",enabled).apply()}
        keep.contentDescription="保存同步历史"
        options.line(R.drawable.devices,"保存同步历史",hint("最近 50 条收发内容保存在手机"),keep){keep.performClick()}
        options.line(R.drawable.send_folder,"文件中转站",hint("离线排队，临时副本保留 24 小时")){
            startActivity(Intent(this,Desk::class.java).putExtra("tab",3))
        }
        options.line(R.drawable.help_circle,"诊断与更新",hint("随贴 1.8.2   ·   查看连接、权限和版本")){diagnose()}
        val codes=toggle("filterCodes",true){enabled->settings.edit().putBoolean("filterCodes",enabled).apply()}
        options.line(R.drawable.clipboard,"跳过疑似验证码",hint("两端独立设置，无法识别所有敏感内容"),codes){codes.performClick()}
        options.line(R.drawable.grid,"添加到控制中心",hint("复制后轻点「发送到电脑」")){addTile()}
        column.place(hint("仅同步连接后的新图，不含子目录。为防止密码或私密图片被发送，敏感操作前请停止同步。").apply{pad(5,4)},top=8)
        Shizuku.addRequestPermissionResultListener(permission)
    }
    private fun diagnose(){
        val net=getSystemService(android.net.ConnectivityManager::class.java)
        val caps=net.getNetworkCapabilities(net.activeNetwork)
        val wifi=caps?.hasTransport(android.net.NetworkCapabilities.TRANSPORT_WIFI)==true
        val power=getSystemService(android.os.PowerManager::class.java).isIgnoringBatteryOptimizations(packageName)
        val media=checkSelfPermission("android.permission.READ_MEDIA_IMAGES")==0
        val pc=Sync.active?.version()?:"未连接"
        val rows=listOf("手机 1.8.2   ·   电脑 $pc"+if(pc=="1.8" || pc.startsWith("1.8.") || pc=="未连接")"" else "，建议升级",
            Sync.active?.status()?:"后台服务未运行，请开启同步",
            if(wifi)"Wi-Fi 已连接" else "未连 Wi-Fi，使用热点时请让电脑加入手机热点",
            if(power)"电池优化已豁免" else "系统仍可限制后台，断连时检查后台耗电设置",
            if(media)"相册已授权" else "相册仅部分授权或未授权",
            if(getSystemService(android.app.NotificationManager::class.java).areNotificationsEnabled())"通知已开启" else "通知未开启")
        android.app.AlertDialog.Builder(this).setTitle("诊断与更新").setMessage(rows.joinToString("\n\n"))
            .setNegativeButton("关闭",null).setNeutralButton("应用设置"){_,_->
                startActivity(Intent(android.provider.Settings.ACTION_APPLICATION_DETAILS_SETTINGS,android.net.Uri.parse("package:"+packageName)))
            }.setPositiveButton("检查更新"){_,_->Updates.check(this)}.show()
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
            count==0->"选择自动发送的相册"
            !canReadImages()->"已选 $count 个相册 · 需照片权限"
            else->"已选 $count 个"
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
                stop();Station.clear(this);settings.edit().clear().apply();ClipShelf.clear(this);FileLog.clear(this)
                catchup.isChecked=false;keep.isChecked=true;auto.isChecked=false;shots.isChecked=false;refreshAlbums()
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
