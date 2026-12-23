package aurora.core.i18n

import aurora.features.library.*

private val cacheKeys = listOf(
    "Playback cache", "Enable playback cache", "Cache size", "Unlimited",
    "Cache retention", "Permanent", "Cache folder", "Cache usage", "Clear cache",
    "Playback history", "Scrobble threshold", "Off",
)

internal val playbackCacheTextKeys: List<String> get() = cacheKeys

internal val playbackCacheStrings: Map<Language, Map<String, String>> = mapOf(
    Language.CHINESE to listOf("播放缓存", "开启播放缓存", "缓存容量", "不限制", "缓存保留时间", "永久", "缓存目录", "缓存占用", "清理缓存", "播放记录", "播放记录上报", "不上报"),
    Language.TRADITIONAL_TW to listOf("播放快取", "開啟播放快取", "快取容量", "不限制", "快取保留時間", "永久", "快取目錄", "快取占用", "清除快取", "播放記錄", "播放記錄回報", "不回報"),
    Language.TRADITIONAL_HK to listOf("播放快取", "開啟播放快取", "快取容量", "不限制", "快取保留時間", "永久", "快取目錄", "快取佔用", "清除快取", "播放記錄", "播放記錄上報", "不上報"),
    Language.ENGLISH to listOf("Playback cache", "Enable playback cache", "Cache size", "Unlimited", "Cache retention", "Permanent", "Cache folder", "Cache usage", "Clear cache", "Playback history", "Scrobble threshold", "Off"),
    Language.GERMAN to listOf("Wiedergabe-Cache", "Wiedergabe-Cache aktivieren", "Cache-Größe", "Unbegrenzt", "Cache-Aufbewahrung", "Dauerhaft", "Cache-Ordner", "Cache-Belegung", "Cache leeren", "Wiedergabeverlauf", "Scrobble-Schwelle", "Aus"),
    Language.FRENCH to listOf("Cache de lecture", "Activer le cache de lecture", "Taille du cache", "Illimité", "Conservation du cache", "Permanent", "Dossier du cache", "Utilisation du cache", "Vider le cache", "Historique de lecture", "Seuil de scrobble", "Désactivé"),
    Language.RUSSIAN to listOf("Кэш воспроизведения", "Включить кэш воспроизведения", "Размер кэша", "Без ограничений", "Хранение кэша", "Постоянно", "Папка кэша", "Занято кэшем", "Очистить кэш", "История воспроизведения", "Порог scrobble", "Выкл."),
    Language.SPANISH to listOf("Caché de reproducción", "Activar caché de reproducción", "Tamaño de caché", "Sin límite", "Retención de caché", "Permanente", "Carpeta de caché", "Uso de caché", "Vaciar caché", "Historial de reproducción", "Umbral de scrobble", "Desactivado"),
    Language.PORTUGUESE_PT to listOf("Cache de reprodução", "Ativar cache de reprodução", "Tamanho da cache", "Sem limite", "Retenção da cache", "Permanente", "Pasta da cache", "Utilização da cache", "Limpar cache", "Histórico de reprodução", "Limiar de scrobble", "Desativado"),
    Language.PORTUGUESE_BR to listOf("Cache de reprodução", "Ativar cache de reprodução", "Tamanho do cache", "Sem limite", "Retenção do cache", "Permanente", "Pasta do cache", "Uso do cache", "Limpar cache", "Histórico de reprodução", "Limite de scrobble", "Desativado"),
    Language.JAPANESE to listOf("再生キャッシュ", "再生キャッシュを有効化", "キャッシュ容量", "無制限", "キャッシュ保持期間", "永久", "キャッシュフォルダー", "キャッシュ使用量", "キャッシュを消去", "再生履歴", "スクロブル閾値", "オフ"),
    Language.KOREAN to listOf("재생 캐시", "재생 캐시 사용", "캐시 크기", "무제한", "캐시 보존 기간", "영구", "캐시 폴더", "캐시 사용량", "캐시 지우기", "재생 기록", "스크로블 기준", "끔"),
    Language.DUTCH to listOf("Weergavecache", "Weergavecache inschakelen", "Cachegrootte", "Onbeperkt", "Cachebewaring", "Permanent", "Cachemap", "Cachegebruik", "Cache wissen", "Afspeelgeschiedenis", "Scrobble-drempel", "Uit"),
    Language.ITALIAN to listOf("Cache di riproduzione", "Attiva cache di riproduzione", "Dimensione cache", "Illimitato", "Conservazione cache", "Permanente", "Cartella cache", "Utilizzo cache", "Svuota cache", "Cronologia di riproduzione", "Soglia di scrobble", "Disattivato"),
    Language.POLISH to listOf("Pamięć podręczna odtwarzania", "Włącz pamięć podręczną odtwarzania", "Rozmiar pamięci podręcznej", "Bez limitu", "Przechowywanie pamięci podręcznej", "Na stałe", "Folder pamięci podręcznej", "Użycie pamięci podręcznej", "Wyczyść pamięć podręczną", "Historia odtwarzania", "Próg scrobble", "Wyłączone"),
    Language.UKRAINIAN to listOf("Кеш відтворення", "Увімкнути кеш відтворення", "Розмір кешу", "Без обмежень", "Зберігання кешу", "Постійно", "Папка кешу", "Використання кешу", "Очистити кеш", "Історія відтворення", "Поріг scrobble", "Вимк."),
    Language.CZECH to listOf("Mezipaměť přehrávání", "Zapnout mezipaměť přehrávání", "Velikost mezipaměti", "Bez omezení", "Uchovávání mezipaměti", "Trvale", "Složka mezipaměti", "Využití mezipaměti", "Vymazat mezipaměť", "Historie přehrávání", "Prahová hodnota scrobble", "Vypnuto"),
    Language.SWEDISH to listOf("Uppspelningscache", "Aktivera uppspelningscache", "Cachestorlek", "Obegränsat", "Cachebevarande", "Permanent", "Cachema", "Cacheanvändning", "Rensa cache", "Uppspelningshistorik", "Scrobble-tröskel", "Av"),
    Language.HUNGARIAN to listOf("Lejátszási gyorsítótár", "Lejátszási gyorsítótár engedélyezése", "Gyorsítótár mérete", "Korlátlan", "Gyorsítótár megőrzése", "Állandó", "Gyorsítótármappa", "Gyorsítótár használata", "Gyorsítótár törlése", "Lejátszási előzmények", "Scrobble-küszöb", "Ki"),
).mapValues { (_, rows) -> cacheKeys.zip(rows).toMap() }
