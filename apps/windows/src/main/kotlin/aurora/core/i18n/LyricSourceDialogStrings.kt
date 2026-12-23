package aurora.core.i18n

import aurora.features.library.*

private val lyricSourceDialogKeys = listOf(
    "Name", "URL (public, LAN or self-hosted)", "Compatible API type",
    "LRCLIB uses /api/get; NetEase uses search + lyric endpoints; LrcAPI uses /lyrics.",
    "Save", "Enter a source name", "Enter a source URL",
)

internal val lyricSourceDialogTextKeys: List<String> get() = lyricSourceDialogKeys

internal val lyricSourceDialogStrings: Map<Language, Map<String, String>> = mapOf(
    Language.CHINESE to listOf("名称", "URL 地址（公网/局域网/自建均可）", "兼容接口类型", "LRCLIB 使用 /api/get；网易云使用搜索+歌词接口；LrcAPI 使用 /lyrics。", "保存", "请填写歌词来源名称", "请填写歌词来源 URL"),
    Language.TRADITIONAL_TW to listOf("名稱", "URL 位址（公網/區域網路/自建皆可）", "相容介面類型", "LRCLIB 使用 /api/get；網易雲使用搜尋+歌詞介面；LrcAPI 使用 /lyrics。", "儲存", "請填寫歌詞來源名稱", "請填寫歌詞來源 URL"),
    Language.TRADITIONAL_HK to listOf("名稱", "URL 地址（公網/區域網絡/自建均可）", "相容介面類型", "LRCLIB 使用 /api/get；網易雲使用搜尋+歌詞介面；LrcAPI 使用 /lyrics。", "儲存", "請填寫歌詞來源名稱", "請填寫歌詞來源 URL"),
    Language.ENGLISH to listOf("Name", "URL (public, LAN or self-hosted)", "Compatible API type", "LRCLIB uses /api/get; NetEase uses search + lyric endpoints; LrcAPI uses /lyrics.", "Save", "Enter a source name", "Enter a source URL"),
    Language.GERMAN to listOf("Name", "URL (öffentlich, LAN oder selbst gehostet)", "Kompatibler API-Typ", "LRCLIB verwendet /api/get; NetEase verwendet Such- und Liedtext-Endpunkte; LrcAPI verwendet /lyrics.", "Speichern", "Quellennamen eingeben", "Quell-URL eingeben"),
    Language.FRENCH to listOf("Nom", "URL (publique, LAN ou auto-hébergée)", "Type d’API compatible", "LRCLIB utilise /api/get ; NetEase utilise la recherche + les points d’accès de paroles ; LrcAPI utilise /lyrics.", "Enregistrer", "Saisissez un nom de source", "Saisissez une URL de source"),
    Language.RUSSIAN to listOf("Имя", "URL (публичный, локальный или собственный)", "Совместимый тип API", "LRCLIB использует /api/get; NetEase — поиск и конечные точки текстов; LrcAPI — /lyrics.", "Сохранить", "Введите имя источника", "Введите URL источника"),
    Language.SPANISH to listOf("Nombre", "URL (pública, LAN o autoalojada)", "Tipo de API compatible", "LRCLIB usa /api/get; NetEase usa búsqueda + endpoints de letras; LrcAPI usa /lyrics.", "Guardar", "Introduce un nombre de fuente", "Introduce una URL de fuente"),
    Language.PORTUGUESE_PT to listOf("Nome", "URL (pública, LAN ou autoalojada)", "Tipo de API compatível", "LRCLIB usa /api/get; NetEase usa pesquisa + endpoints de letras; LrcAPI usa /lyrics.", "Guardar", "Introduza um nome de fonte", "Introduza um URL de fonte"),
    Language.PORTUGUESE_BR to listOf("Nome", "URL (pública, LAN ou auto-hospedada)", "Tipo de API compatível", "LRCLIB usa /api/get; NetEase usa pesquisa + endpoints de letras; LrcAPI usa /lyrics.", "Salvar", "Digite um nome de fonte", "Digite uma URL de fonte"),
    Language.JAPANESE to listOf("名前", "URL（公開・LAN・セルフホスト可）", "互換 API タイプ", "LRCLIB は /api/get、NetEase は検索+歌詞エンドポイント、LrcAPI は /lyrics を使用します。", "保存", "歌詞ソース名を入力してください", "歌詞ソースの URL を入力してください"),
    Language.KOREAN to listOf("이름", "URL(공용, LAN 또는 자체 호스팅)", "호환 API 유형", "LRCLIB는 /api/get, NetEase는 검색+가사 엔드포인트, LrcAPI는 /lyrics를 사용합니다.", "저장", "가사 소스 이름을 입력하세요", "가사 소스 URL을 입력하세요"),
    Language.DUTCH to listOf("Naam", "URL (openbaar, LAN of zelf gehost)", "Compatibel API-type", "LRCLIB gebruikt /api/get; NetEase gebruikt zoeken + songtekst-endpoints; LrcAPI gebruikt /lyrics.", "Opslaan", "Voer een bronnaam in", "Voer een bron-URL in"),
    Language.ITALIAN to listOf("Nome", "URL (pubblica, LAN o self-hosted)", "Tipo di API compatibile", "LRCLIB usa /api/get; NetEase usa ricerca + endpoint dei testi; LrcAPI usa /lyrics.", "Salva", "Inserisci un nome per la sorgente", "Inserisci un URL per la sorgente"),
    Language.POLISH to listOf("Nazwa", "URL (publiczny, LAN lub własny)", "Zgodny typ API", "LRCLIB używa /api/get; NetEase używa wyszukiwania + endpointów tekstów; LrcAPI używa /lyrics.", "Zapisz", "Podaj nazwę źródła", "Podaj URL źródła"),
    Language.UKRAINIAN to listOf("Назва", "URL (публічний, локальний або власний)", "Сумісний тип API", "LRCLIB використовує /api/get; NetEase — пошук і кінцеві точки текстів; LrcAPI — /lyrics.", "Зберегти", "Введіть назву джерела", "Введіть URL джерела"),
    Language.CZECH to listOf("Název", "URL (veřejná, LAN nebo vlastní)", "Kompatibilní typ API", "LRCLIB používá /api/get; NetEase používá vyhledávání + koncové body textů; LrcAPI používá /lyrics.", "Uložit", "Zadejte název zdroje", "Zadejte URL zdroje"),
    Language.SWEDISH to listOf("Namn", "URL (offentlig, LAN eller egen server)", "Kompatibel API-typ", "LRCLIB använder /api/get; NetEase använder sökning + låttextslutpunkter; LrcAPI använder /lyrics.", "Spara", "Ange ett källnamn", "Ange en käll-URL"),
    Language.HUNGARIAN to listOf("Név", "URL (nyilvános, LAN vagy saját üzemeltetésű)", "Kompatibilis API-típus", "A LRCLIB a /api/get, a NetEase a keresés + dalszöveg végpontok, a LrcAPI a /lyrics végpontot használja.", "Mentés", "Add meg a forrás nevét", "Add meg a forrás URL-jét"),
).mapValues { (_, rows) -> lyricSourceDialogKeys.zip(rows).toMap() }
