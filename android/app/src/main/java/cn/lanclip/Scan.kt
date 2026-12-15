@file:Suppress("DEPRECATION")
package cn.lanclip

import android.app.Activity
import android.content.Intent
import android.hardware.Camera
import android.os.Bundle
import android.view.*
import android.widget.*
import com.google.zxing.*
import com.google.zxing.common.HybridBinarizer
import com.google.zxing.qrcode.QRCodeReader
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicBoolean

class Scan:Activity(),SurfaceHolder.Callback {
    private var camera:Camera?=null
    private val pool=Executors.newSingleThreadExecutor()
    private val busy=AtomicBoolean()
    override fun onCreate(saved:Bundle?){
        super.onCreate(saved)
        val frame=FrameLayout(this)
        val surface=SurfaceView(this)
        frame.addView(surface)
        frame.addView(TextView(this).apply{
            text="将电脑上的二维码放在画面中央"
            setTextColor(-1);setBackgroundColor(0xB0203040.toInt())
            gravity=Gravity.CENTER;textSize=17f;setPadding(30,60,30,60)
        }, FrameLayout.LayoutParams(-1,-2,Gravity.BOTTOM))
        setContentView(frame)
        surface.holder.addCallback(this)
    }
    override fun surfaceCreated(holder:SurfaceHolder){
        runCatching{
            val cam=Camera.open()
            camera=cam
            val p=cam.parameters
            val size=p.supportedPreviewSizes.minBy{ kotlin.math.abs(it.width-1280)+kotlin.math.abs(it.height-720) }
            p.setPreviewSize(size.width,size.height)
            if(Camera.Parameters.FOCUS_MODE_CONTINUOUS_PICTURE in p.supportedFocusModes)
                p.focusMode=Camera.Parameters.FOCUS_MODE_CONTINUOUS_PICTURE
            cam.parameters=p
            cam.setDisplayOrientation(90);cam.setPreviewDisplay(holder)
            cam.setPreviewCallback{data,_->
                if(data!=null && !pool.isShutdown && busy.compareAndSet(false,true)){
                    pool.execute{
                        val result=runCatching{
                            val source=PlanarYUVLuminanceSource(data,size.width,size.height,0,0,size.width,size.height,false)
                            QRCodeReader().decode(BinaryBitmap(HybridBinarizer(source))).text
                        }.getOrNull()
                        if(result!=null)runOnUiThread{
                            setResult(RESULT_OK,Intent().putExtra("qr",result));finish()
                        } else busy.set(false)
                    }
                }
            }
            cam.startPreview()
        }.onFailure{toast("摄像头不可用，请检查授权");finish()}
    }
    override fun surfaceChanged(holder:SurfaceHolder,format:Int,width:Int,height:Int){}
    override fun surfaceDestroyed(holder:SurfaceHolder){
        camera?.apply{setPreviewCallback(null);release()};camera=null
    }
    override fun onDestroy(){pool.shutdownNow();super.onDestroy()}
}
