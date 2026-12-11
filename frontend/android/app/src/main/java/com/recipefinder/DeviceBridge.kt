package com.recipefinder

import android.app.Activity
import android.content.Intent
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.Base64
import com.facebook.react.ReactPackage
import com.facebook.react.bridge.*
import com.facebook.react.uimanager.ViewManager
import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

class DeviceBridgePackage : ReactPackage {
  override fun createNativeModules(context: ReactApplicationContext): List<NativeModule> = listOf(DeviceBridge(context))
  override fun createViewManagers(context: ReactApplicationContext): List<ViewManager<*, *>> = emptyList()
}

class DeviceBridge(private val ctx: ReactApplicationContext) : ReactContextBaseJavaModule(ctx) {
  private var pending: Promise? = null
  private val sessionStore = if (BuildConfig.API_ORIGIN.startsWith("https://")) {
    "recipefinder_session_" + android.net.Uri.encode(BuildConfig.API_ORIGIN)
  } else {
    "recipefinder_session"
  }
  private val prefs = ctx.getSharedPreferences(sessionStore, 0)
  private val alias = "recipefinder_session_aes_v1"
  override fun getName() = "DeviceBridge"
  override fun getConstants(): Map<String, Any> = mapOf("apiOrigin" to BuildConfig.API_ORIGIN)
  init {
    ctx.addActivityEventListener(object : BaseActivityEventListener() {
      override fun onActivityResult(activity: Activity, requestCode: Int, resultCode: Int, data: Intent?) {
        if (requestCode != 4701) return
        val promise = pending ?: return
        pending = null
        val uri = data?.data
        if (resultCode != Activity.RESULT_OK || uri == null) { promise.resolve(null); return }
        try {
          val type = ctx.contentResolver.getType(uri) ?: "application/octet-stream"
          val result = Arguments.createMap()
          result.putString("uri", uri.toString())
          result.putString("type", type)
          result.putString("name", "photo." + when(type) {"image/png" -> "png"; "image/webp" -> "webp"; else -> "jpg"})
          promise.resolve(result)
        } catch (e: Exception) { promise.reject("PHOTO", "Не удалось открыть фото", e) }
      }
    })
  }
  private fun key(): SecretKey {
    val store = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
    (store.getKey(alias, null) as? SecretKey)?.let { return it }
    return KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore").apply {
      init(KeyGenParameterSpec.Builder(alias, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
        .setBlockModes(KeyProperties.BLOCK_MODE_GCM).setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE).build())
    }.generateKey()
  }
  @ReactMethod fun saveSession(value: String?, promise: Promise) {
    try {
      if (value == null) { prefs.edit().clear().commit(); promise.resolve(null); return }
      val cipher = Cipher.getInstance("AES/GCM/NoPadding").apply { init(Cipher.ENCRYPT_MODE, key()) }
      val encrypted = cipher.doFinal(value.toByteArray(Charsets.UTF_8))
      val stored = Base64.encodeToString(cipher.iv, Base64.NO_WRAP) + ":" + Base64.encodeToString(encrypted, Base64.NO_WRAP)
      if (!prefs.edit().putString("encrypted", stored).commit()) throw IllegalStateException("Cannot persist session")
      promise.resolve(null)
    } catch (e: Exception) { promise.reject("STORAGE", "Не удалось сохранить вход", e) }
  }
  @ReactMethod fun loadSession(promise: Promise) {
    try {
      val stored = prefs.getString("encrypted", null) ?: run { promise.resolve(null); return }
      val parts = stored.split(":")
      val cipher = Cipher.getInstance("AES/GCM/NoPadding").apply { init(Cipher.DECRYPT_MODE, key(), GCMParameterSpec(128, Base64.decode(parts[0], Base64.NO_WRAP))) }
      promise.resolve(String(cipher.doFinal(Base64.decode(parts[1], Base64.NO_WRAP)), Charsets.UTF_8))
    } catch (_: Exception) { prefs.edit().clear().commit(); promise.resolve(null) }
  }
  @ReactMethod fun pickPhoto(promise: Promise) {
    val activity = ctx.currentActivity ?: run { promise.reject("PHOTO", "Экран ещё не открыт"); return }
    if (pending != null) { promise.reject("PHOTO", "Выбор фотографии уже открыт"); return }
    pending = promise
    val intent = Intent(Intent.ACTION_OPEN_DOCUMENT).apply { type = "image/*"; addCategory(Intent.CATEGORY_OPENABLE) }
    try { activity.startActivityForResult(intent, 4701) }
    catch (e: Exception) { pending = null; promise.reject("PHOTO", "Не удалось открыть выбор фото", e) }
  }
}
