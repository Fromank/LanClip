package cn.lanclip

import android.app.Activity
import android.app.AlertDialog
import android.content.*
import android.graphics.*
import android.graphics.drawable.GradientDrawable
import android.os.*
import android.text.TextUtils
import android.view.*
import android.widget.*
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

class Desk:Activity() {
    private val ui=Handler(Looper.getMainLooper())
    private val stamp=SimpleDateFormat("MM-dd HH:mm",Locale.getDefault())
    private val tabs=listOf("剪贴板","待补传","传输中心","中转站")
    private lateinit var filters:LinearLayout
    private lateinit var search:EditText
    private var starred=false
    private var query=""
    private var previousSearch=""
    private val hits=mutableMapOf<java.io.File,Boolean>()
    private val filterTask=Runnable{query=search.text.toString().trim();show(0)}
    private lateinit var nav:LinearLayout
    private lateinit var list:LinearLayout
    private lateinit var scroll:ScrollView
    private lateinit var hint:TextView
    private lateinit var clear:TextView
    private var page=0
    @Volatile private var serial=0
    private var previous:List<Any>?=null
    private val ink="#192A4A"
    private val muted="#536788"
    private val accent="#2754BF"
    private fun dp(n:Int)=(resources.displayMetrics.density*n).toInt()
    private fun bg(c:String,r:Int=14)=GradientDrawable().apply{setColor(Color.parseColor(c));cornerRadius=dp(r).toFloat()}
    private fun box(horizontal:Boolean=false)=LinearLayout(this).apply{
        orientation=if(horizontal)LinearLayout.HORIZONTAL else LinearLayout.VERTICAL
        if(horizontal)gravity=Gravity.CENTER_VERTICAL
    }
    private fun LinearLayout.put(v:View,w:Int=-1,h:Int=-2,weight:Float=0f,top:Int=0,left:Int=0){
        addView(v,LinearLayout.LayoutParams(if(w>0)dp(w)else w,if(h>0)dp(h)else h,weight).apply{
            topMargin=dp(top);leftMargin=dp(left)
        })
    }
    private fun label(t:String,size:Int=14,tint:String=ink,strong:Boolean=false)=TextView(this).apply{
        text=t;textSize=size.toFloat();setTextColor(Color.parseColor(tint))
        if(strong)setTypeface(Typeface.DEFAULT_BOLD)
    }
    private fun button(t:String,f:()->Unit)=Button(this).apply{
        text=t;textSize=14f;isAllCaps=false
        setTextColor(Color.parseColor(accent))
        minWidth=0;minimumWidth=0;minHeight=dp(48);stateListAnimator=null
        background=android.graphics.drawable.RippleDrawable(android.content.res.ColorStateList.valueOf(0x242753DB),bg("#EEF3FF",12),null)
        setPadding(dp(7),dp(6),dp(7),dp(6))
        setOnClickListener{f()}
    }
    private fun tile()=box().apply{
        background=bg("#FFFFFF",18);setPadding(dp(14),dp(12),dp(14),dp(12))
        list.put(this,top=10)
    }
    override fun onCreate(saved:Bundle?){
        super.onCreate(saved)
        val screen=box()
        screen.setOnApplyWindowInsetsListener{v,i->
            val b=i.getInsets(WindowInsets.Type.systemBars() or WindowInsets.Type.displayCutout())
            val side=maxOf(dp(16),(v.width-b.left-b.right-dp(570))/2)
            v.setPadding(side+b.left,b.top+dp(6),side+b.right,b.bottom);i
        }
        val header=box(true)
        header.put(button("返回"){finish()},56)
        header.put(label("随贴记录",19,ink,true),0,-2,1f,left=12)
        clear=button("清空"){confirmClear()}
        header.put(clear,58)
        screen.put(header)
        nav=box(true).apply{background=bg("#E5EAF6");setPadding(dp(3),dp(3),dp(3),dp(3))}
        tabs.forEachIndexed{i,title->nav.put(button(title){show(i)},0,-2,1f)}
        screen.put(nav,top=12)
        filters=box(true)
        search=EditText(this).apply{
            hint="搜索全文";isSingleLine=true;textSize=15f;setPadding(dp(12),0,dp(12),0)
            setTextColor(Color.parseColor(ink));background=bg("#FFFFFF")
            addTextChangedListener(object:android.text.TextWatcher{
                override fun beforeTextChanged(s:CharSequence?,a:Int,b:Int,n:Int){}
                override fun onTextChanged(s:CharSequence?,a:Int,b:Int,n:Int){}
                override fun afterTextChanged(s:android.text.Editable?){ui.removeCallbacks(filterTask);ui.postDelayed(filterTask,260)}
            })
        }
        filters.put(search,0,48,1f)
        lateinit var star:Button
        star=button("☆ 收藏"){starred=!starred;star.text=if(starred)"★ 已收藏" else "☆ 收藏";show(0)}
        filters.put(star,86,left=8)
        screen.put(filters,top=10)
        hint=label("",13,muted)
        screen.put(hint,top=12)
        list=box().apply{setPadding(0,0,0,dp(20))}
        scroll=ScrollView(this).apply{addView(list)}
        screen.put(scroll,-1,0,1f)
        setContentView(screen)
        show((saved?.getInt("tab")?:intent.getIntExtra("tab",0)).coerceIn(0,3))
    }
    override fun onSaveInstanceState(outState:Bundle){outState.putInt("tab",page);super.onSaveInstanceState(outState)}
    private fun show(i:Int){
        page=i;serial++;previous=null;ui.removeCallbacks(filterTask)
        filters.visibility=if(i==0)View.VISIBLE else View.GONE
        clear.text=if(i==3)"添加" else "清空"
        if(i==0)query=search.text.toString().trim()
        list.removeAllViews();scroll.scrollTo(0,0)
        tabs.indices.forEach{index->
            val tab=nav.getChildAt(index) as Button
            tab.isSelected=i==index
            tab.setTextColor(Color.parseColor(if(tab.isSelected)accent else muted))
            tab.background=android.graphics.drawable.RippleDrawable(android.content.res.ColorStateList.valueOf(0x202750CF),
                bg(if(tab.isSelected)"#FFFFFF" else "#00FFFFFF",11),null)
        }
        hint.text="正在读取…";clear.isEnabled=false
        refresh()
    }
    private val pulse=object:Runnable{
        override fun run(){
            when(page){
                0->refreshClips()
                1->renderMissed()
                2->renderJobs()
                3->renderStation()
            }
            ui.postDelayed(this,if(page==2)500L else 1500L)
        }
    }
    private fun refresh(){ui.removeCallbacks(pulse);pulse.run()}
    override fun onResume(){super.onResume();refresh()}
    override fun onPause(){ui.removeCallbacks(pulse);serial++;previous=null;super.onPause()}
    override fun onDestroy(){ui.removeCallbacksAndMessages(null);super.onDestroy()}
    private fun confirmClear(){
        if(page==3){
            startActivityForResult(Intent(Intent.ACTION_OPEN_DOCUMENT).apply{
                type="*/*";addCategory(Intent.CATEGORY_OPENABLE);putExtra(Intent.EXTRA_ALLOW_MULTIPLE,true)
            },42)
            return
        }
        val detail=when(page){
            0->"移除手机上的未收藏历史，保留收藏、当前剪贴板和电脑历史。"
            1->"移除所有待补传记录，保留相册原图。"
            else->"移除已结束的传输记录，保留文件。"
        }
        AlertDialog.Builder(this).setTitle("清空"+tabs[page]+"？").setMessage(detail)
            .setNegativeButton("取消",null).setPositiveButton("清空"){_,_->
                when(page){0->ClipShelf.clear(this,true);1->Outbox.remove(this);else->FileLog.clear(this)}
                show(page)
            }.show()
    }
    private fun changed(records:List<Any>,message:String,empty:String):Boolean{
        hint.text=message
        clear.isEnabled=records.isNotEmpty();clear.alpha=if(clear.isEnabled)1f else .5f
        if(records==previous)return false
        previous=records;serial++
        list.removeAllViews()
        if(records.isEmpty()){
            val card=tile()
            card.put(label(empty,15,muted).apply{gravity=Gravity.CENTER;setPadding(0,dp(38),0,dp(38))})
        }
        return true
    }
    private fun preview(card:LinearLayout,open:()->java.io.InputStream?){
        val version=serial
        val img=ImageView(this).apply{
            background=bg("#F4F6FC",10);clipToOutline=true;contentDescription="图片预览"
        }
        card.put(img,h=108,top=8)
        ClipShelf.io.execute{
            if(version!=serial)return@execute
            val bmp=ClipShelf.thumb(open)
            ui.post{
                if(version!=serial)return@post
                if(bmp!=null)img.setImageBitmap(bmp)
                else{
                    val index=card.indexOfChild(img)
                    card.removeView(img)
                    card.addView(label("图片不可用，请检查原图和照片权限",13,muted),index)
                }
            }
        }
    }
    private fun refreshClips(){
        val version=serial
        val key=query
        ClipShelf.io.execute{
            if(version!=serial)return@execute
            if(previousSearch!=key){previousSearch=key;hits.clear()}
            val items=ClipShelf.items(this).filter{(!starred || it.star) && (key.isEmpty() ||
                if(it.picture)"图片".contains(key) else hits.getOrPut(it.file){runCatching{it.file.readText().contains(key,true)}.getOrDefault(false)})}
            ui.post{
                if(version!=serial || page!=0 || isDestroyed)return@post
                val mode=if(settings.getBoolean("keepHistory",true))"最近 50 条，收藏长期保留 · 点内容查看详情" else "已暂停保存新的同步记录"
                if(!changed(items,mode,"暂无记录，收发文字或图片后会显示在这里"))return@post
                for(item in items){
                    val card=tile()
                    val head=box(true)
                    head.put(label((if(item.fromPc)"来自电脑" else "本机发送")+"   ·   "+stamp.format(Date(item.time)),13,accent,true),0,-2,1f)
                    head.put(button(if(item.star)"★" else "☆"){
                        ClipShelf.io.execute{runCatching{ClipShelf.toggle(item)};ui.post{if(page==0)refreshClips()}}
                    }.apply{contentDescription=if(item.star)"取消收藏" else "收藏";textSize=21f},48)
                    card.put(head)
                    card.setOnClickListener{detail(item)}
                    if(item.picture)preview(card){item.file.inputStream()} else{
                        val text=label("",15).apply{maxLines=4;ellipsize=TextUtils.TruncateAt.END}
                        card.put(text,top=8)
                        ClipShelf.io.execute{
                            val value=runCatching{item.snippet()}.getOrDefault("内容不可用")
                            ui.post{text.text=value}
                        }
                    }
                    val actions=box(true)
                    actions.put(button("复制"){use(item,false)},0,-2,1f)
                    actions.put(button("发到电脑"){use(item,true)},0,-2,1.4f,left=6)
                    actions.put(button("删除"){
                        ClipShelf.io.execute{ClipShelf.delete(item);ui.post{if(!isDestroyed && page==0)refreshClips()}}
                    },0,-2,1f,left=6)
                    card.put(actions,top=10)
                }
            }
        }
    }
    private fun use(item:ClipShelf.Item,send:Boolean){
        val version=serial
        ClipShelf.io.execute{
            val frame=runCatching{item.frame()}.getOrNull()
            val image=if(!send && item.picture && frame!=null)runCatching{ClipShelf.imageClip(this,frame)}.getOrNull() else null
            ui.post{
                if(isDestroyed || isFinishing || version!=serial)return@post
                if(frame==null){toast("记录已失效");return@post}
                if(send){
                    toast(if(Sync.active?.resend(frame)==true)"已提交，回到首页查看确认状态" else "请先连接电脑")
                    return@post
                }
                runCatching{
                    val clip=if(item.picture)requireNotNull(image).first else{
                        val value=String(frame,1,frame.size-1)
                        Sync.active?.markCopied(value)
                        ClipData.newPlainText("随贴",value)
                    }
                    getSystemService(ClipboardManager::class.java).setPrimaryClip(clip)
                    if(image!=null)ClipShelf.placed(this,image.second)
                    toast("已复制")
                }.onFailure{toast("复制失败，请重试")}
            }
        }
    }
    private fun renderMissed(){
        val rows=Outbox.list(this)
        val mode=if(settings.getBoolean("catchup",false))"仅手动补传。确认写入电脑后自动移出列表。" else "在首页开启离线补传后，记录断线期间的新图。"
        if(!changed(rows,mode,"没有待补传的图片"))return
        for(item in rows){
            val card=tile()
            card.put(label((if(item.shot)"截图" else "相册图片")+"   ·   "+stamp.format(Date(item.date*1000)),13,accent,true))
            preview(card){if(Outbox.allowed(this,item))contentResolver.openInputStream(item.uri) else null}
            val actions=box(true)
            actions.put(button("补传到电脑"){
                val sync=Sync.active
                if(sync==null || !sync.ready())toast("请先连接电脑")
                else sync.resend(item){msg->toast(msg)}
            },0,-2,1.5f)
            actions.put(button("忽略"){Outbox.remove(this,item);renderMissed()},0,-2,1f,left=8)
            card.put(actions,top=10)
        }
    }
    private val jobViews=mutableMapOf<String,Pair<TextView,ProgressBar>>()
    private fun renderJobs(){
        val jobs=FileLog.all(this)
        if(changed(jobs.map{it.key to it.state},"下载 / 随贴   ·   离线队列和续传请看中转站","暂无文件传输记录")){
            jobViews.clear()
            for(job in jobs){
                val card=tile()
                card.put(label((if(job.from!=null)"发往电脑" else "来自电脑")+"   ·   "+stamp.format(Date(job.date))+"   ·   "+job.state,13,accent,true))
                card.put(label(job.name,16,ink,true).apply{maxLines=2;ellipsize=TextUtils.TruncateAt.MIDDLE},top=6)
                val detail=label("",13,muted)
                val bar=ProgressBar(this,null,android.R.attr.progressBarStyleHorizontal)
                card.put(detail,top=5)
                if(job.active){
                    card.put(bar,h=8,top=6)
                    card.put(button("取消传输"){
                        Sync.active?.cancelFile(job.key)
                    }.apply{isEnabled=job.state=="传输中"},top=8)
                }else if(job.saved!=null){
                    val actions=box(true)
                    actions.put(button("打开文件"){open(job.saved,false)},0,-2,1f)
                    actions.put(button("分享"){open(job.saved,true)},0,-2,1f,left=8)
                    card.put(actions,top=8)
                }else if(job.from?.scheme=="lanclip" && job.state!="已保存"){
                    card.put(button("查看中转站"){show(3)},top=8)
                }else if(job.from!=null && job.state!="已保存"){
                    card.put(button("重新发送"){
                        val service=Sync.active
                        if(service==null){toast("请先连接电脑");return@button}
                        val error=service.sendFiles(listOf(job.from)){toast(it)}
                        toast(error?:"正在重试，若授权已过期请重新选择文件")
                    },top=8)
                }
                jobViews[job.key]=detail to bar
            }
        }
        for(job in jobs){
            val (detail,bar)=jobViews[job.key]?:continue
            detail.text=job.summary()+(if(job.active && job.size>0)" · "+job.progress+"%" else "")
            bar.isIndeterminate=job.active && job.size<0
            bar.progress=job.progress
        }
    }
    private fun open(uri:android.net.Uri,share:Boolean){
        runCatching{
            val mime=contentResolver.getType(uri)?:"application/octet-stream"
            val intent=if(share)Intent(Intent.ACTION_SEND).apply{
                type=mime;putExtra(Intent.EXTRA_STREAM,uri);clipData=ClipData.newUri(contentResolver,"随贴",uri)
            } else Intent(Intent.ACTION_VIEW).setDataAndType(uri,mime)
            intent.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
            startActivity(if(share)Intent.createChooser(intent,"分享文件") else intent)
        }.onFailure{toast("文件已移动或没有可用的应用")}
    }
    private fun detail(item:ClipShelf.Item){
        val dialog=AlertDialog.Builder(this).setTitle(if(item.picture)"图片预览" else "文字详情")
            .setNegativeButton("关闭",null).setPositiveButton("复制"){_,_->use(item,false)}
        ClipShelf.io.execute{
            if(item.picture){
                val opts=BitmapFactory.Options().apply{inJustDecodeBounds=true}
                BitmapFactory.decodeFile(item.file.path,opts)
                opts.inJustDecodeBounds=false
                opts.inSampleSize=1
                while(maxOf(opts.outWidth,opts.outHeight)/opts.inSampleSize>3000)opts.inSampleSize*=2
                val bmp=BitmapFactory.decodeFile(item.file.path,opts)
                ui.post{
                    if(isFinishing || isDestroyed)return@post
                    if(bmp==null){toast("图片不可用");return@post}
                    val img=ImageView(this).apply{setImageBitmap(bmp);adjustViewBounds=true}
                    val viewport=ScrollView(this).apply{addView(HorizontalScrollView(context).apply{addView(img)})}
                    var zoom=1f
                    val area=box()
                    area.put(button("点击放大 · 1×"){
                        zoom=if(zoom>=3)1f else zoom+1
                        val width=(viewport.width*zoom).toInt()
                        img.layoutParams=img.layoutParams.apply{this.width=width;height=(width.toLong()*bmp.height/bmp.width).toInt()}
                        (area.getChildAt(0) as Button).text="点击切换 · "+zoom.toInt()+"×"
                    })
                    area.put(viewport)
                    dialog.setView(area).show()
                    viewport.post{img.layoutParams=img.layoutParams.apply{width=viewport.width;height=(width.toLong()*bmp.height/bmp.width).toInt()}}
                }
            }else{
                val text=runCatching{item.file.readText()}.getOrNull()
                ui.post{
                    if(isFinishing || isDestroyed)return@post
                    if(text==null){toast("文字不可用");return@post}
                    val body=label(text,16).apply{
                        setTextIsSelectable(true);setPadding(dp(20),dp(8),dp(20),dp(8))
                        if(text.contains("\n"))typeface=Typeface.MONOSPACE
                    }
                    val uri=android.net.Uri.parse(text.trim())
                    if(uri.scheme in listOf("https","http") && !uri.host.isNullOrEmpty() && !text.contains("\n"))
                        dialog.setNeutralButton("打开网址"){_,_->runCatching{startActivity(Intent(Intent.ACTION_VIEW,uri))}.onFailure{toast("没有浏览器")}}
                    dialog.setView(ScrollView(this).apply{addView(body)}).show()
                }
            }
        }
    }
    @Deprecated("platform result")
    override fun onActivityResult(code:Int,result:Int,data:Intent?){
        super.onActivityResult(code,result,data)
        if(code!=42 || result!=RESULT_OK || data==null)return
        val files=buildList{
            data.data?.let{add(it)}
            data.clipData?.let{clip->for(i in 0 until clip.itemCount)clip.getItemAt(i).uri?.let{add(it)}}
        }.distinct()
        if(settings.getString("pin","").isNullOrEmpty()){toast("请先配对电脑");return}
        toast("正在准备副本")
        Station.stage(this,files,true){ui.post{toast(it);if(page==3)renderStation()}}
    }
    private fun renderStation(){
        val local=Station.all(this)
        val remote=Station.remote.filter{it.expires>System.currentTimeMillis()}
        val active=Station.current
        val redraw=changed((local+remote).map{it to (active==it.id)},"副本保留 24 小时 · 两端运行随贴时可取件","点右上角添加文件，电脑可按需取件")
        clear.isEnabled=true;clear.alpha=1f
        if(!redraw)return
        for(j in remote+local){
            val card=tile()
            val other=j in remote
            val state=when{
                other->"来自电脑"
                j.offer->"等待电脑取件"
                j.id==active->"传输中"
                j.tries>=3->"等待重试"
                else->"排队中"
            }
            card.put(label(state+"   ·   "+stamp.format(Date(j.expires))+" 到期",13,accent,true))
            card.put(label(j.name,16,ink,true),top=6)
            card.put(label("%.2f MB".format(j.size/1048576.0),13,muted),top=4)
            val actions=box(true)
            if(other)actions.put(button("保存到手机"){toast(if(Sync.active?.fetch(j.id)==true)"已请求，请查看传输中心" else "请先连接电脑")})
            else if(j.id==active)actions.put(button("查看进度"){show(2)})
            else{
                if(j.offer || j.tries>=3)actions.put(button(if(j.offer)"直接发送" else "重试"){Station.retry(this,j.id);renderStation()},0,-2,1f)
                actions.put(button("移除副本"){Station.remove(this,j.id);renderStation()},0,-2,1f,left=4)
            }
            card.put(actions,top=8)
        }
    }
}
