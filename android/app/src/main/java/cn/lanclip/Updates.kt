package cn.lanclip

import android.app.AlertDialog
import android.content.Intent
import android.util.Base64
import androidx.core.content.FileProvider
import java.io.File
import java.net.URL
import java.security.*
import org.json.JSONObject

internal object Updates {
    private const val base="https://github.com/Fromank/LanClip/releases/"
    private fun stream(path:String)=URL(base+path).openConnection().apply{
        connectTimeout=12000;readTimeout=30000
    }.getInputStream()
    fun check(a:Home){
        val waiting=AlertDialog.Builder(a).setTitle("检查更新").setMessage("正在连接 GitHub…").setNegativeButton("取消",null).show()
        Thread{
            runCatching{
                val env=JSONObject(stream("latest/download/update.json").use{input->
                    val data=java.io.ByteArrayOutputStream()
                    val block=ByteArray(4096)
                    while(true){
                        val n=input.read(block)
                        if(n<0)break
                        require(data.size()+n<=65536)
                        data.write(block,0,n)
                    }
                    data.toString("UTF-8")
                })
                val payload=Base64.decode(env.getString("data"),0)
                val pub=Base64.decode(a.assets.open("release.pub").use{it.readBytes()},0)
                val key=KeyFactory.getInstance("RSA").generatePublic(java.security.spec.X509EncodedKeySpec(pub))
                check(Signature.getInstance("SHA256withRSA").run{
                    initVerify(key);update(payload);verify(Base64.decode(env.getString("signature"),0))
                })
                val info=JSONObject(String(payload))
                val version=info.getString("version")
                require(Regex("[0-9]+\\.[0-9]+\\.[0-9]+").matches(version))
                val newer=info.getLong("code")>a.packageManager.getPackageInfo(a.packageName,0).longVersionCode
                a.runOnUiThread{
                    if(!waiting.isShowing || a.isDestroyed)return@runOnUiThread
                    waiting.dismiss()
                    if(!newer){a.toast("已是最新版本");return@runOnUiThread}
                    AlertDialog.Builder(a).setTitle("随贴 $version").setMessage(info.getString("notes"))
                        .setNegativeButton("取消",null).setPositiveButton("下载并安装"){_,_->download(a,version,info.getString("apk"))}.show()
                }
            }.onFailure{a.runOnUiThread{if(waiting.isShowing){waiting.dismiss();a.toast("无法获取已签名版本，请检查 GitHub 连接")}}}
        }.start()
    }
    private fun download(a:Home,v:String,expected:String){
        val dialog=AlertDialog.Builder(a).setTitle("下载随贴 $v").setMessage("正在下载并校验安装包…").setCancelable(false).show()
        Thread{
            val file=File(File(a.cacheDir,"updates").apply{mkdirs()},"LanClip-$v.apk")
            runCatching{
                val hash=MessageDigest.getInstance("SHA-256")
                DigestInputStream(stream("download/v$v/LanClip.apk"),hash).use{input->
                    file.outputStream().use{out->val block=ByteArray(65536)
                        while(true){val n=input.read(block);if(n<0)break;check(out.channel.position()+n<268435456);out.write(block,0,n)}
                    }
                }
                check(hash.digest().joinToString(""){"%02x".format(it)}.equals(expected,true))
                a.runOnUiThread{
                    if(a.isDestroyed)return@runOnUiThread
                    dialog.dismiss()
                    runCatching{
                        val uri=FileProvider.getUriForFile(a,a.packageName+".images",file)
                        a.startActivity(Intent(Intent.ACTION_VIEW).setDataAndType(uri,"application/vnd.android.package-archive")
                            .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION))
                    }.onFailure{a.toast("无法启动系统安装器")}
                }
            }.onFailure{file.delete();a.runOnUiThread{if(!a.isDestroyed){dialog.dismiss();a.toast("下载或校验失败，已取消更新")}}}
        }.start()
    }
}
