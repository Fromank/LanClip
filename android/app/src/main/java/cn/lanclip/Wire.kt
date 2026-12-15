package cn.lanclip

import android.content.Context
import okhttp3.*
import okio.ByteString
import okio.ByteString.Companion.toByteString
import java.net.*
import java.security.MessageDigest
import java.security.cert.CertificateException
import java.security.cert.X509Certificate
import java.util.concurrent.TimeUnit
import javax.net.ssl.SSLContext
import javax.net.ssl.X509TrustManager

internal val Context.settings get() = getSharedPreferences("lanclip",Context.MODE_PRIVATE)
internal const val LIMIT = 16*1024*1024
internal fun local(ip:String) = ip.matches(Regex("[0-9]{1,3}(\\.[0-9]{1,3}){3}")) &&
    runCatching { InetAddress.getByName(ip).isSiteLocalAddress }.getOrDefault(false)

internal class Wire(@Volatile private var address:String, private val pin:String,
                    private var pairing:Boolean, private var token:String,
                    private val save:(String,String)->Unit, val onFrame:(ByteArray)->Unit) {
    constructor(app:Context, onFrame:(ByteArray)->Unit):this(
        app.settings.getString("ip","")!!,app.settings.getString("pin","")!!,
        app.settings.contains("invite"),app.settings.getString("invite",null) ?: app.settings.getString("key","")!!,
        {ip,key->app.settings.edit().putString("ip",ip).putString("key",key).remove("invite").apply()},onFrame)
    @Volatile private var socket:WebSocket? = null
    @Volatile private var busy=false
    @Volatile var ready=false
        private set
    @Volatile var filesReady=false
        private set
    var connected:()->Unit={}
    var disconnected:()->Unit={}
    @Volatile var status="正在连接"
        private set
    @Volatile private var closed=false
    private var discovery:DatagramSocket?=null
    private val trust = object:X509TrustManager {
        override fun getAcceptedIssuers() = emptyArray<X509Certificate>()
        override fun checkClientTrusted(chain:Array<X509Certificate>,type:String) { throw CertificateException() }
        override fun checkServerTrusted(chain:Array<X509Certificate>,type:String) {
            val leaf=chain.firstOrNull() ?: throw CertificateException()
            val hash=MessageDigest.getInstance("SHA-256").digest(leaf.encoded).toByteString().hex()
            if (!hash.equals(pin,ignoreCase=true)) throw CertificateException("Wrong device")
            leaf.checkValidity()
        }
    }
    private val tls=SSLContext.getInstance("TLS").apply { init(null,arrayOf(trust),null) }
    private val client=OkHttpClient.Builder()
        .proxy(Proxy.NO_PROXY)
        .dns(object:Dns {
            override fun lookup(hostname:String):List<InetAddress> {
                if (hostname!="lanclip.local" || !local(address)) throw UnknownHostException()
                return listOf(InetAddress.getByName(address))
            }
        })
        .sslSocketFactory(tls.socketFactory,trust)
        .followRedirects(false).followSslRedirects(false)
        .connectTimeout(4,TimeUnit.SECONDS).readTimeout(6,TimeUnit.SECONDS)
        .pingInterval(12,TimeUnit.SECONDS).build()
    fun discover() {
        Thread({
            runCatching {
                DatagramSocket(39452).use { udp ->
                    discovery=udp
                    udp.soTimeout=4000
                    while(!closed) {
                        val packet=DatagramPacket(ByteArray(128),128)
                        try { udp.receive(packet) } catch(_:SocketTimeoutException){continue}
                        val ip=packet.address.hostAddress ?: continue
                        if (!ready && local(ip) && String(packet.data,0,packet.length)=="LC1|$pin") address=ip
                    }
                }
            }
        },"discovery").start()
    }
    @Synchronized fun connect(){
        if (closed || busy || ready || pin.isBlank()) return
        busy=true
        val request=Request.Builder().url("wss://lanclip.local:39451/clip")
            .header("X-Files","1").header("X-Token",token).header("X-Pair",if(pairing)"1" else "0").build()
        socket=client.newWebSocket(request,object:WebSocketListener(){
            override fun onMessage(ws:WebSocket,text:String){
                synchronized(this@Wire){
                    if(closed || socket!==ws)return
                    if(ready){if(text=="FILES1")filesReady=true;return}
                    if(!text.matches(Regex("OK\\|[a-zA-Z0-9+/]{43}="))){ws.cancel();return}
                    token=text.substringAfter('|')
                    pairing=false
                    save(address,token)
                    connected()
                    status="已连接  ·  $address"
                    ready=true;busy=false
                }
            }
            override fun onMessage(ws:WebSocket,bytes:ByteString){
                if(!closed && socket===ws && ready && bytes.size in 2..LIMIT+1) onFrame(bytes.toByteArray())
            }
            override fun onClosing(ws:WebSocket,code:Int,reason:String){ws.close(1000,null);lost(ws,null)}
            override fun onClosed(ws:WebSocket,code:Int,reason:String)=lost(ws,null)
            override fun onFailure(ws:WebSocket,t:Throwable,response:Response?)=lost(ws,response?.code)
        })
    }
    @Synchronized private fun lost(ws:WebSocket,code:Int?){
        if(socket!==ws)return
        ready=false;filesReady=false;busy=false;socket=null;disconnected()
        status=when(code){
            401->"配对失效，请在电脑解除配对后重新扫码"
            503->"电脑已暂停"
            else->"等待电脑  ·  $address"
        }
    }
    fun send(frame:ByteArray)=ready && frame.size in 2..LIMIT+1 && socket?.send(frame.toByteString())==true
    @Synchronized fun close(){
        closed=true;ready=false;filesReady=false;discovery?.close();socket?.cancel();socket=null;disconnected()
        client.connectionPool.evictAll();client.dispatcher.executorService.shutdown()
    }
}
