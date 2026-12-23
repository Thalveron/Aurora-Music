package aurora.core.i18n

import aurora.features.library.*

private val backgroundKeys = listOf(
    "Background", "Background URL", "Local background", "Upload background",
    "Now-playing background", "Background effects", "Apply", "Clear",
)

internal val appearanceBackgroundTextKeys: List<String> get() = backgroundKeys

internal val appearanceBackgroundStrings: Map<Language, Map<String, String>> = mapOf(
    Language.CHINESE to listOf("背景", "背景链接", "本地背景", "上传背景", "播放页背景", "背景效果", "应用", "清除"),
    Language.TRADITIONAL_TW to listOf("背景", "背景連結", "本機背景", "上傳背景", "播放頁背景", "背景效果", "套用", "清除"),
    Language.TRADITIONAL_HK to listOf("背景", "背景連結", "本機背景", "上傳背景", "播放頁背景", "背景效果", "套用", "清除"),
    Language.ENGLISH to listOf("Background", "Background URL", "Local background", "Upload background", "Now-playing background", "Background effects", "Apply", "Clear"),
    Language.GERMAN to listOf("Hintergrund", "Hintergrund-URL", "Lokaler Hintergrund", "Hintergrund hochladen", "Hintergrund der Wiedergabeseite", "Hintergrundeffekte", "Anwenden", "Löschen"),
    Language.FRENCH to listOf("Arrière-plan", "URL de l’arrière-plan", "Arrière-plan local", "Importer un arrière-plan", "Arrière-plan de lecture", "Effets d’arrière-plan", "Appliquer", "Effacer"),
    Language.RUSSIAN to listOf("Фон", "URL фона", "Локальный фон", "Загрузить фон", "Фон страницы воспроизведения", "Эффекты фона", "Применить", "Очистить"),
    Language.SPANISH to listOf("Fondo", "URL del fondo", "Fondo local", "Subir fondo", "Fondo de reproducción", "Efectos de fondo", "Aplicar", "Borrar"),
    Language.PORTUGUESE_PT to listOf("Fundo", "URL do fundo", "Fundo local", "Carregar fundo", "Fundo da reprodução", "Efeitos de fundo", "Aplicar", "Limpar"),
    Language.PORTUGUESE_BR to listOf("Plano de fundo", "URL do plano de fundo", "Plano de fundo local", "Enviar plano de fundo", "Plano de fundo da reprodução", "Efeitos do plano de fundo", "Aplicar", "Limpar"),
    Language.JAPANESE to listOf("背景", "背景 URL", "ローカル背景", "背景をアップロード", "再生ページの背景", "背景エフェクト", "適用", "クリア"),
    Language.KOREAN to listOf("배경", "배경 URL", "로컬 배경", "배경 업로드", "재생 페이지 배경", "배경 효과", "적용", "지우기"),
    Language.DUTCH to listOf("Achtergrond", "Achtergrond-URL", "Lokale achtergrond", "Achtergrond uploaden", "Achtergrond van afspeelpagina", "Achtergrondeffecten", "Toepassen", "Wissen"),
    Language.ITALIAN to listOf("Sfondo", "URL sfondo", "Sfondo locale", "Carica sfondo", "Sfondo della riproduzione", "Effetti sfondo", "Applica", "Cancella"),
    Language.POLISH to listOf("Tło", "URL tła", "Tło lokalne", "Prześlij tło", "Tło strony odtwarzania", "Efekty tła", "Zastosuj", "Wyczyść"),
    Language.UKRAINIAN to listOf("Фон", "URL фону", "Локальний фон", "Завантажити фон", "Фон сторінки відтворення", "Ефекти фону", "Застосувати", "Очистити"),
    Language.CZECH to listOf("Pozadí", "URL pozadí", "Místní pozadí", "Nahrát pozadí", "Pozadí přehrávání", "Efekty pozadí", "Použít", "Vymazat"),
    Language.SWEDISH to listOf("Bakgrund", "Bakgrunds-URL", "Lokal bakgrund", "Ladda upp bakgrund", "Bakgrund för uppspelning", "Bakgrundseffekter", "Använd", "Rensa"),
    Language.HUNGARIAN to listOf("Háttér", "Háttér URL", "Helyi háttér", "Háttér feltöltése", "Lejátszási oldal háttere", "Háttéreffektek", "Alkalmaz", "Törlés"),
).mapValues { (_, rows) -> backgroundKeys.zip(rows).toMap() }
