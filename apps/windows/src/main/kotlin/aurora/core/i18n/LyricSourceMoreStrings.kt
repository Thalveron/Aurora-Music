package aurora.core.i18n

import aurora.features.library.*

private val lyricSourceMoreKeys = listOf(
    "Matched in priority order; only enabled sources are requested. All disabled stops online matching.",
    "Enable lyric source: ", "Raise this lyric source's priority", "Lower this lyric source's priority",
    "Testing connection…", "Send a real request to check this lyric source",
    "Change name, URL or compatible API type", "Remove this custom lyric source",
    "Invalid lyric source URL: ",
)

internal val lyricSourceMoreTextKeys: List<String> get() = lyricSourceMoreKeys

internal val lyricSourceMoreStrings: Map<Language, Map<String, String>> = mapOf(
    Language.CHINESE to listOf(
        "按优先级依次匹配；只会请求已启用的歌词源。全部禁用时停止在线匹配。",
        "启用歌词来源：", "提高这个歌词来源的匹配优先级", "降低这个歌词来源的匹配优先级",
        "正在测试连接…", "向这个歌词源发送真实请求，检查接口是否可用",
        "修改名称、地址或接口类型", "从列表删除这个自定义歌词来源", "歌词来源地址无效：",
    ),
    Language.TRADITIONAL_TW to listOf(
        "依優先順序比對；只會請求已啟用的歌詞來源。全部停用時停止線上比對。",
        "啟用歌詞來源：", "提高這個歌詞來源的比對優先順序", "降低這個歌詞來源的比對優先順序",
        "正在測試連線…", "向這個歌詞來源傳送真實請求，檢查介面是否可用",
        "修改名稱、網址或介面類型", "從清單刪除這個自訂歌詞來源", "歌詞來源網址無效：",
    ),
    Language.TRADITIONAL_HK to listOf(
        "按優先次序比對；只會請求已啟用的歌詞來源。全部停用時停止線上比對。",
        "啟用歌詞來源：", "提高這個歌詞來源的比對優先次序", "降低這個歌詞來源的比對優先次序",
        "正在測試連線…", "向這個歌詞來源傳送真實請求，檢查介面是否可用",
        "修改名稱、網址或介面類型", "從清單刪除這個自訂歌詞來源", "歌詞來源網址無效：",
    ),
    Language.ENGLISH to listOf(
        "Matched in priority order; only enabled sources are requested. All disabled stops online matching.",
        "Enable lyric source: ", "Raise this lyric source's priority", "Lower this lyric source's priority",
        "Testing connection…", "Send a real request to check this lyric source",
        "Change name, URL or compatible API type", "Remove this custom lyric source",
        "Invalid lyric source URL: ",
    ),
    Language.GERMAN to listOf(
        "Abgleich in Prioritätsreihenfolge; nur aktivierte Quellen werden angefragt. Sind alle deaktiviert, wird die Online-Suche beendet.",
        "Liedtextquelle aktivieren: ", "Priorität dieser Liedtextquelle erhöhen", "Priorität dieser Liedtextquelle verringern",
        "Verbindung wird getestet…", "Eine echte Anfrage an diese Liedtextquelle senden, um die Schnittstelle zu prüfen",
        "Name, URL oder kompatiblen API-Typ ändern", "Diese benutzerdefinierte Liedtextquelle entfernen",
        "Ungültige URL der Liedtextquelle: ",
    ),
    Language.FRENCH to listOf(
        "Correspondance par ordre de priorité ; seules les sources activées sont interrogées. Tout désactiver arrête la recherche en ligne.",
        "Activer la source de paroles : ", "Augmenter la priorité de cette source", "Réduire la priorité de cette source",
        "Test de la connexion…", "Envoyer une vraie requête pour vérifier cette source de paroles",
        "Modifier le nom, l’URL ou le type d’API compatible", "Supprimer cette source de paroles personnalisée",
        "URL de source de paroles invalide : ",
    ),
    Language.RUSSIAN to listOf(
        "Сопоставление по приоритету; запрашиваются только включённые источники. Если все выключены, онлайн-поиск прекращается.",
        "Включить источник текстов: ", "Повысить приоритет этого источника", "Понизить приоритет этого источника",
        "Проверка соединения…", "Отправить реальный запрос для проверки этого источника текстов",
        "Изменить имя, URL или совместимый тип API", "Удалить этот пользовательский источник текстов",
        "Недопустимый URL источника текстов: ",
    ),
    Language.SPANISH to listOf(
        "Coincidencia por orden de prioridad; solo se consultan las fuentes activadas. Si todas están desactivadas, se detiene la búsqueda en línea.",
        "Activar fuente de letras: ", "Aumentar la prioridad de esta fuente", "Reducir la prioridad de esta fuente",
        "Probando conexión…", "Enviar una solicitud real para comprobar esta fuente de letras",
        "Cambiar nombre, URL o tipo de API compatible", "Eliminar esta fuente de letras personalizada",
        "URL de fuente de letras no válida: ",
    ),
    Language.PORTUGUESE_PT to listOf(
        "Correspondência por ordem de prioridade; apenas as fontes ativadas são consultadas. Se todas estiverem desativadas, a pesquisa online para.",
        "Ativar fonte de letras: ", "Aumentar a prioridade desta fonte", "Reduzir a prioridade desta fonte",
        "A testar ligação…", "Enviar um pedido real para verificar esta fonte de letras",
        "Alterar nome, URL ou tipo de API compatível", "Remover esta fonte de letras personalizada",
        "URL da fonte de letras inválido: ",
    ),
    Language.PORTUGUESE_BR to listOf(
        "Correspondência por ordem de prioridade; apenas as fontes ativadas são consultadas. Se todas estiverem desativadas, a busca online para.",
        "Ativar fonte de letras: ", "Aumentar a prioridade desta fonte", "Reduzir a prioridade desta fonte",
        "Testando conexão…", "Enviar uma solicitação real para verificar esta fonte de letras",
        "Alterar nome, URL ou tipo de API compatível", "Remover esta fonte de letras personalizada",
        "URL da fonte de letras inválido: ",
    ),
    Language.JAPANESE to listOf(
        "優先順位の順に照合し、有効なソースのみを問い合わせます。すべて無効にするとオンライン検索を停止します。",
        "歌詞ソースを有効化: ", "この歌詞ソースの優先度を上げる", "この歌詞ソースの優先度を下げる",
        "接続をテスト中…", "この歌詞ソースに実際のリクエストを送って確認",
        "名前、URL、互換 API タイプを変更", "このカスタム歌詞ソースを削除",
        "歌詞ソースの URL が無効です: ",
    ),
    Language.KOREAN to listOf(
        "우선순위 순서로 일치시키며 활성화된 소스만 요청합니다. 모두 비활성화하면 온라인 검색을 중지합니다.",
        "가사 소스 사용: ", "이 가사 소스의 우선순위 높이기", "이 가사 소스의 우선순위 낮추기",
        "연결 테스트 중…", "이 가사 소스에 실제 요청을 보내 확인",
        "이름, URL 또는 호환 API 유형 변경", "이 사용자 지정 가사 소스 삭제",
        "가사 소스 URL이 잘못되었습니다: ",
    ),
    Language.DUTCH to listOf(
        "Overeenkomst op prioriteitsvolgorde; alleen ingeschakelde bronnen worden opgevraagd. Alles uitschakelen stopt online zoeken.",
        "Songtekstbron inschakelen: ", "Prioriteit van deze songtekstbron verhogen", "Prioriteit van deze songtekstbron verlagen",
        "Verbinding testen…", "Een echte aanvraag naar deze songtekstbron sturen om deze te controleren",
        "Naam, URL of compatibel API-type wijzigen", "Deze aangepaste songtekstbron verwijderen",
        "Ongeldige URL van songtekstbron: ",
    ),
    Language.ITALIAN to listOf(
        "Corrispondenza in ordine di priorità; vengono interrogate solo le sorgenti attive. Disattivandole tutte si interrompe la ricerca online.",
        "Attiva sorgente dei testi: ", "Aumenta la priorità di questa sorgente", "Riduci la priorità di questa sorgente",
        "Verifica connessione…", "Invia una richiesta reale per verificare questa sorgente dei testi",
        "Cambia nome, URL o tipo di API compatibile", "Rimuovi questa sorgente dei testi personalizzata",
        "URL della sorgente dei testi non valido: ",
    ),
    Language.POLISH to listOf(
        "Dopasowanie według priorytetu; zapytania trafiają tylko do włączonych źródeł. Wyłączenie wszystkich zatrzymuje wyszukiwanie online.",
        "Włącz źródło tekstów: ", "Zwiększ priorytet tego źródła", "Zmniejsz priorytet tego źródła",
        "Testowanie połączenia…", "Wyślij rzeczywiste zapytanie, aby sprawdzić to źródło tekstów",
        "Zmień nazwę, URL lub zgodny typ API", "Usuń to niestandardowe źródło tekstów",
        "Nieprawidłowy URL źródła tekstów: ",
    ),
    Language.UKRAINIAN to listOf(
        "Зіставлення за пріоритетом; запити надсилаються лише до ввімкнених джерел. Якщо всі вимкнено, онлайн-пошук припиняється.",
        "Увімкнути джерело текстів: ", "Підвищити пріоритет цього джерела", "Знизити пріоритет цього джерела",
        "Перевірка з’єднання…", "Надіслати реальний запит для перевірки цього джерела текстів",
        "Змінити назву, URL або сумісний тип API", "Видалити це користувацьке джерело текстів",
        "Недійсний URL джерела текстів: ",
    ),
    Language.CZECH to listOf(
        "Párování podle priority; dotazují se pouze zapnuté zdroje. Vypnutí všech zastaví online hledání.",
        "Zapnout zdroj textů: ", "Zvýšit prioritu tohoto zdroje", "Snížit prioritu tohoto zdroje",
        "Testování připojení…", "Odeslat skutečný požadavek pro ověření tohoto zdroje textů",
        "Změnit název, URL nebo kompatibilní typ API", "Odebrat tento vlastní zdroj textů",
        "Neplatná URL zdroje textů: ",
    ),
    Language.SWEDISH to listOf(
        "Matchning i prioritetsordning; endast aktiverade källor efterfrågas. Om alla inaktiveras stoppas onlinesökningen.",
        "Aktivera låttextkälla: ", "Höj prioriteten för denna låttextkälla", "Sänk prioriteten för denna låttextkälla",
        "Testar anslutning…", "Skicka en riktig förfrågan för att kontrollera denna låttextkälla",
        "Ändra namn, URL eller kompatibel API-typ", "Ta bort denna anpassade låttextkälla",
        "Ogiltig URL för låttextkälla: ",
    ),
    Language.HUNGARIAN to listOf(
        "Prioritási sorrendben párosít; csak az engedélyezett forrásokat kéri le. Ha mind ki van kapcsolva, az online keresés leáll.",
        "Dalszövegforrás engedélyezése: ", "A dalszövegforrás prioritásának növelése", "A dalszövegforrás prioritásának csökkentése",
        "Kapcsolat tesztelése…", "Valódi kérés küldése a dalszövegforrás ellenőrzéséhez",
        "Név, URL vagy kompatibilis API-típus módosítása", "Ennek az egyéni dalszövegforrásnak az eltávolítása",
        "Érvénytelen dalszövegforrás-URL: ",
    ),
).mapValues { (_, rows) -> lyricSourceMoreKeys.zip(rows).toMap() }
