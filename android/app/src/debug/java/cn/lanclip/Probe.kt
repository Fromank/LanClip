package cn.lanclip
import java.io.File
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import android.graphics.BitmapFactory

object Probe {
    @JvmStatic fun main(args:Array<String>){
        android.os.Looper.prepareMainLooper()
        val bmp=BitmapFactory.decodeFile(args.single())
        val pixels=IntArray(bmp.width*bmp.height)
        bmp.getPixels(pixels,0,bmp.width,0,0,bmp.width,bmp.height)
        val source=com.google.zxing.RGBLuminanceSource(bmp.width,bmp.height,pixels)
        val qr=com.google.zxing.BinaryBitmap(com.google.zxing.common.HybridBinarizer(source))
        val fields=com.google.zxing.qrcode.QRCodeReader().decode(qr).text.split('|')
        check(fields.size==4 && fields.first()=="LC1")
        println("QR OK")
        Class.forName("android.content.IClipboard").methods.filter{it.name=="getPrimaryClipDescription" || it.name=="getPrimaryClip"}.forEach{println(it.toString())}
        println("Reader API resolved")
        val latch=CountDownLatch(4)
        lateinit var w:Wire
        w=Wire("10.0.2.2",fields[2],true,fields[3],{_,_->println("TLS paired")}){ data->
            if(data[0].toInt()==1)check(String(data,1,data.size-1)=="LanClip-integration")
            else check(BitmapFactory.decodeByteArray(data,1,data.size-1).width==2)
            check(w.deliver(data){ok->check(ok==true);println("ACK");latch.countDown()})
            println("Decoded and echoed "+data[0])
            latch.countDown()
            true
        }
        w.connect()
        val ok=latch.await(16,TimeUnit.SECONDS)
        println("probe $ok "+w.status)
        Thread.sleep(600)
        w.close()
        kotlin.system.exitProcess(if(ok)0 else 1)
    }
}
