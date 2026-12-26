package cn.lanclip

import android.app.Activity
import android.content.Intent
import android.net.Uri
import android.os.Bundle
import android.widget.*

// Keep the granting activity alive while streaming shared content.
class Share:Activity(){
    override fun onCreate(saved:Bundle?){
        super.onCreate(saved)
        if(intent.action!=Intent.ACTION_SEND && intent.action!=Intent.ACTION_SEND_MULTIPLE){finish();return}
        val files=runCatching{
            buildList<Uri>{
                intent.getParcelableExtra(Intent.EXTRA_STREAM,Uri::class.java)?.let{add(it)}
                intent.getParcelableArrayListExtra(Intent.EXTRA_STREAM,Uri::class.java)?.let{addAll(it)}
                intent.clipData?.let{c->for(i in 0 until c.itemCount)c.getItemAt(i).uri?.let{add(it)}}
            }.distinct()
        }.getOrDefault(emptyList())
        val text=intent.getCharSequenceExtra(Intent.EXTRA_TEXT)?.toString().orEmpty()
        if(files.any{it.scheme!="content"} || (files.isEmpty() && text.isBlank())){
            toast("无法读取分享内容，请从随贴选择文件");finish();return
        }
        val panel=LinearLayout(this).apply{orientation=LinearLayout.VERTICAL;setPadding(48,40,48,28)}
        val description=TextView(this).apply{
            textSize=17f
            this.text=if(files.isNotEmpty())"将 "+files.size+" 个文件发到已配对电脑？" else "将文字发到电脑剪贴板？\n\n"+text.take(160)
        }
        val offer=Button(this)
        val send=Button(this).apply{this.text="发送到电脑"}
        val cancel=Button(this).apply{this.text="取消";setOnClickListener{finish()}}
        send.setOnClickListener{
            val service=Sync.active
            if(service==null || files.isEmpty() && !service.ready()){toast("请先在随贴中连接电脑");return@setOnClickListener}
            if(files.isEmpty()){
                toast(if(service.sendText(text))"文字已发出" else "文字未发出");finish()
            }else{
                val error=service.sendFiles(files){msg->toast(msg);finish()}
                if(error!=null){toast(error);return@setOnClickListener}
                send.isEnabled=false;offer.isEnabled=false;cancel.visibility=android.view.View.GONE
                description.text="正在准备副本，请保持此窗口打开"
            }
        }
        panel.addView(description);panel.addView(send)
        if(files.isNotEmpty())panel.addView(offer.apply{
            this.text="仅放入中转站 · 24 小时"
            setOnClickListener{
                if(Sync.active==null){toast("请先启动随贴");return@setOnClickListener}
                isEnabled=false;send.isEnabled=false
                Station.stage(this@Share,files,true){runOnUiThread{toast(it);finish()}}
            }
        })
        panel.addView(cancel)
        setContentView(panel)
    }
}
