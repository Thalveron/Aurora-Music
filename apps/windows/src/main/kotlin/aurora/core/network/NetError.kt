package aurora.core.network

import java.net.ConnectException
import java.net.SocketTimeoutException
import java.net.UnknownHostException
import java.net.http.HttpTimeoutException
import javax.net.ssl.SSLException
import aurora.core.i18n.*
import aurora.core.logging.*

/**
 * Turns the exception a connection attempt produced into something a user can act on.
 * "HTTP 401" alone does not tell anyone whether the address is wrong, the server is down,
 * or the password expired.
 */
internal object NetError {
    fun describe(error: Throwable): String {
        val raw = (error.message ?: error.javaClass.simpleName).trim()
        return when {
            error is UnknownHostException || raw.contains("UnknownHost", true) ->
                tr("域名解析失败，请检查地址拼写或网络", "DNS lookup failed; check the address or your network")

            error is ConnectException || raw.contains("Connection refused", true) ->
                tr("无法连接：端口未开放或服务器未启动", "Cannot connect: port closed or server not running")

            error is HttpTimeoutException || error is SocketTimeoutException || raw.contains("timed out", true) ->
                tr("连接超时，地址不可达或被防火墙拦截", "Timed out: address unreachable or blocked by a firewall")

            error is SSLException || raw.contains("SSL", true) || raw.contains("certificate", true) ->
                tr("TLS 握手失败：证书不受信任，或该端口不是 https", "TLS handshake failed: untrusted certificate, or this port is not https")

            raw.contains("401") ->
                tr("认证失败（401）：凭据无效或已被服务器撤销", "Not authorised (401): credentials are invalid or revoked")

            raw.contains("403") ->
                tr("被拒绝（403）：账号没有访问权限", "Forbidden (403): this account has no access")

            raw.contains("404") ->
                tr("路径不存在（404）：地址可能缺少子路径，例如 /stable", "Not found (404): the address may need a sub path such as /stable")

            raw.contains("429") ->
                tr("请求过多（429）：服务器限流，请稍后再试", "Too many requests (429): the server is rate limiting")

            raw.startsWith("5") || Regex("HTTP 5\\d\\d").containsMatchIn(raw) ->
                tr("服务器内部错误：", "Server error: ") + DiagLogger.redact(raw)

            else -> DiagLogger.redact(raw)
        }
    }
}
