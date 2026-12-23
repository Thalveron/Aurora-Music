package aurora.features.playback

import aurora.features.library.*

private val cacheUiKeys = listOf(
    "24 hours", "7 days", "30 days", "Choose cache folder", "Choose",
    "Open cache folder", "Open the cache folder in Explorer",
    "Could not open cache folder: ", "Local music and downloads are not included",
)

internal val playbackCacheUiTextKeys: List<String> get() = cacheUiKeys

internal val playbackCacheUiStrings: Map<Language, Map<String, String>> = mapOf(
    Language.CHINESE to listOf("24 小时", "7 天", "30 天", "选择缓存目录", "选择", "打开缓存目录", "在资源管理器中打开缓存目录", "无法打开缓存目录：", "不包含本地音乐和下载歌曲"),
    Language.TRADITIONAL_TW to listOf("24 小時", "7 天", "30 天", "選擇快取目錄", "選擇", "開啟快取目錄", "在檔案總管中開啟快取目錄", "無法開啟快取目錄：", "不包含本機音樂與下載歌曲"),
    Language.TRADITIONAL_HK to listOf("24 小時", "7 天", "30 天", "選擇快取目錄", "選擇", "開啟快取目錄", "在檔案總管中開啟快取目錄", "無法開啟快取目錄：", "不包含本機音樂及下載歌曲"),
    Language.ENGLISH to listOf("24 hours", "7 days", "30 days", "Choose cache folder", "Choose", "Open cache folder", "Open the cache folder in Explorer", "Could not open cache folder: ", "Local music and downloads are not included"),
    Language.GERMAN to listOf("24 Stunden", "7 Tage", "30 Tage", "Cache-Ordner auswählen", "Auswählen", "Cache-Ordner öffnen", "Cache-Ordner im Explorer öffnen", "Cache-Ordner konnte nicht geöffnet werden: ", "Lokale Musik und Downloads sind nicht enthalten"),
    Language.FRENCH to listOf("24 heures", "7 jours", "30 jours", "Choisir le dossier du cache", "Choisir", "Ouvrir le dossier du cache", "Ouvrir le dossier du cache dans l’Explorateur", "Impossible d’ouvrir le dossier du cache : ", "La musique locale et les téléchargements ne sont pas inclus"),
    Language.RUSSIAN to listOf("24 часа", "7 дней", "30 дней", "Выбрать папку кэша", "Выбрать", "Открыть папку кэша", "Открыть папку кэша в Проводнике", "Не удалось открыть папку кэша: ", "Локальная музыка и загрузки не учитываются"),
    Language.SPANISH to listOf("24 horas", "7 días", "30 días", "Elegir carpeta de caché", "Elegir", "Abrir carpeta de caché", "Abrir la carpeta de caché en el Explorador", "No se pudo abrir la carpeta de caché: ", "La música local y las descargas no se incluyen"),
    Language.PORTUGUESE_PT to listOf("24 horas", "7 dias", "30 dias", "Escolher pasta da cache", "Escolher", "Abrir pasta da cache", "Abrir a pasta da cache no Explorador", "Não foi possível abrir a pasta da cache: ", "A música local e as transferências não são incluídas"),
    Language.PORTUGUESE_BR to listOf("24 horas", "7 dias", "30 dias", "Escolher pasta do cache", "Escolher", "Abrir pasta do cache", "Abrir a pasta do cache no Explorador", "Não foi possível abrir a pasta do cache: ", "A música local e os downloads não são incluídos"),
    Language.JAPANESE to listOf("24 時間", "7 日", "30 日", "キャッシュフォルダーを選択", "選択", "キャッシュフォルダーを開く", "エクスプローラーでキャッシュフォルダーを開く", "キャッシュフォルダーを開けませんでした: ", "ローカル音楽とダウンロードは含まれません"),
    Language.KOREAN to listOf("24시간", "7일", "30일", "캐시 폴더 선택", "선택", "캐시 폴더 열기", "탐색기에서 캐시 폴더 열기", "캐시 폴더를 열 수 없습니다: ", "로컬 음악과 다운로드는 포함되지 않습니다"),
    Language.DUTCH to listOf("24 uur", "7 dagen", "30 dagen", "Cachemap kiezen", "Kiezen", "Cachemap openen", "Cachemap openen in Verkenner", "Kan cachemap niet openen: ", "Lokale muziek en downloads zijn niet inbegrepen"),
    Language.ITALIAN to listOf("24 ore", "7 giorni", "30 giorni", "Scegli cartella cache", "Scegli", "Apri cartella cache", "Apri la cartella cache in Esplora file", "Impossibile aprire la cartella cache: ", "La musica locale e i download non sono inclusi"),
    Language.POLISH to listOf("24 godziny", "7 dni", "30 dni", "Wybierz folder pamięci podręcznej", "Wybierz", "Otwórz folder pamięci podręcznej", "Otwórz folder pamięci podręcznej w Eksploratorze", "Nie można otworzyć folderu pamięci podręcznej: ", "Muzyka lokalna i pobrane pliki nie są uwzględniane"),
    Language.UKRAINIAN to listOf("24 години", "7 днів", "30 днів", "Вибрати папку кешу", "Вибрати", "Відкрити папку кешу", "Відкрити папку кешу в Проводнику", "Не вдалося відкрити папку кешу: ", "Локальна музика й завантаження не враховуються"),
    Language.CZECH to listOf("24 hodin", "7 dní", "30 dní", "Vybrat složku mezipaměti", "Vybrat", "Otevřít složku mezipaměti", "Otevřít složku mezipaměti v Průzkumníku", "Složku mezipaměti nelze otevřít: ", "Místní hudba a stahování se nezapočítávají"),
    Language.SWEDISH to listOf("24 timmar", "7 dagar", "30 dagar", "Välj cachemapp", "Välj", "Öppna cachemapp", "Öppna cachemappen i Utforskaren", "Det gick inte att öppna cachemappen: ", "Lokal musik och nedladdningar ingår inte"),
    Language.HUNGARIAN to listOf("24 óra", "7 nap", "30 nap", "Gyorsítótármappa kiválasztása", "Kiválasztás", "Gyorsítótármappa megnyitása", "Gyorsítótármappa megnyitása az Intézőben", "Nem sikerült megnyitni a gyorsítótármappát: ", "A helyi zene és a letöltések nincsenek benne"),
).mapValues { (_, rows) -> cacheUiKeys.zip(rows).toMap() }
