package aurora.core.i18n

import aurora.features.library.*

private val shortcutActionKeys = listOf(
    "Play / pause", "Next track", "Previous track", "Seek forward 5s", "Seek back 5s",
    "Volume up", "Volume down", "Toggle shuffle", "Cycle repeat mode", "Search shortcut",
    "Toggle desktop lyrics", "Settings", "Shortcut help",
)

internal val shortcutActionTextKeys: List<String> get() = shortcutActionKeys

internal val shortcutActionStrings: Map<Language, Map<String, String>> = mapOf(
    Language.CHINESE to listOf("播放 / 暂停", "下一首", "上一首", "快进 5 秒", "快退 5 秒", "音量 +5", "音量 -5", "随机播放开关", "切换循环模式", "搜索", "显示 / 隐藏桌面歌词", "设置", "快捷键帮助"),
    Language.TRADITIONAL_TW to listOf("播放 / 暫停", "下一首", "上一首", "快進 5 秒", "快退 5 秒", "音量 +5", "音量 -5", "隨機播放開關", "切換循環模式", "搜尋", "顯示 / 隱藏桌面歌詞", "設定", "快速鍵說明"),
    Language.TRADITIONAL_HK to listOf("播放 / 暫停", "下一首", "上一首", "快進 5 秒", "快退 5 秒", "音量 +5", "音量 -5", "隨機播放開關", "切換循環模式", "搜尋", "顯示 / 隱藏桌面歌詞", "設定", "快捷鍵說明"),
    Language.ENGLISH to listOf("Play / pause", "Next track", "Previous track", "Seek forward 5s", "Seek back 5s", "Volume up", "Volume down", "Toggle shuffle", "Cycle repeat mode", "Search shortcut", "Toggle desktop lyrics", "Settings", "Shortcut help"),
    Language.GERMAN to listOf("Wiedergabe / Pause", "Nächster Titel", "Vorheriger Titel", "5 s vorspulen", "5 s zurückspulen", "Lauter", "Leiser", "Zufallswiedergabe umschalten", "Wiederholungsmodus wechseln", "Suchen", "Desktop-Liedtexte ein-/ausblenden", "Einstellungen", "Tastenkürzel-Hilfe"),
    Language.FRENCH to listOf("Lecture / pause", "Titre suivant", "Titre précédent", "Avancer de 5 s", "Reculer de 5 s", "Volume +", "Volume −", "Activer/désactiver la lecture aléatoire", "Changer le mode de répétition", "Rechercher", "Afficher/masquer les paroles du bureau", "Paramètres", "Aide des raccourcis"),
    Language.RUSSIAN to listOf("Воспроизведение / пауза", "Следующий трек", "Предыдущий трек", "Вперёд на 5 с", "Назад на 5 с", "Громче", "Тише", "Переключить случайный порядок", "Сменить режим повтора", "Поиск", "Показать/скрыть текст на рабочем столе", "Настройки", "Справка по горячим клавишам"),
    Language.SPANISH to listOf("Reproducir / pausar", "Siguiente pista", "Pista anterior", "Avanzar 5 s", "Retroceder 5 s", "Subir volumen", "Bajar volumen", "Alternar aleatorio", "Cambiar modo de repetición", "Buscar", "Mostrar/ocultar letras del escritorio", "Ajustes", "Ayuda de atajos"),
    Language.PORTUGUESE_PT to listOf("Reproduzir / pausar", "Faixa seguinte", "Faixa anterior", "Avançar 5 s", "Recuar 5 s", "Aumentar volume", "Baixar volume", "Alternar aleatório", "Mudar modo de repetição", "Pesquisar", "Mostrar/ocultar letras no ambiente de trabalho", "Definições", "Ajuda dos atalhos"),
    Language.PORTUGUESE_BR to listOf("Reproduzir / pausar", "Próxima faixa", "Faixa anterior", "Avançar 5 s", "Voltar 5 s", "Aumentar volume", "Diminuir volume", "Alternar aleatório", "Alternar modo de repetição", "Pesquisar", "Mostrar/ocultar letras na área de trabalho", "Configurações", "Ajuda dos atalhos"),
    Language.JAPANESE to listOf("再生 / 一時停止", "次の曲", "前の曲", "5 秒進む", "5 秒戻る", "音量を上げる", "音量を下げる", "シャッフル切替", "リピートモード切替", "検索", "デスクトップ歌詞の表示切替", "設定", "ショートカットヘルプ"),
    Language.KOREAN to listOf("재생 / 일시정지", "다음 곡", "이전 곡", "5초 앞으로", "5초 뒤로", "볼륨 높이기", "볼륨 낮추기", "셔플 전환", "반복 모드 전환", "검색", "데스크톱 가사 표시 전환", "설정", "단축키 도움말"),
    Language.DUTCH to listOf("Afspelen / pauzeren", "Volgend nummer", "Vorig nummer", "5 s vooruit", "5 s terug", "Volume omhoog", "Volume omlaag", "Shuffle aan/uit", "Herhaalmodus wisselen", "Zoeken", "Songtekst op bureaublad tonen/verbergen", "Instellingen", "Sneltoetshulp"),
    Language.ITALIAN to listOf("Riproduci / pausa", "Brano successivo", "Brano precedente", "Avanti di 5 s", "Indietro di 5 s", "Alza volume", "Abbassa volume", "Attiva/disattiva casuale", "Cambia modalità di ripetizione", "Cerca", "Mostra/nascondi testi sul desktop", "Impostazioni", "Guida alle scorciatoie"),
    Language.POLISH to listOf("Odtwórz / pauza", "Następny utwór", "Poprzedni utwór", "Do przodu o 5 s", "Do tyłu o 5 s", "Głośniej", "Ciszej", "Przełącz losowo", "Zmień tryb powtarzania", "Szukaj", "Pokaż/ukryj teksty na pulpicie", "Ustawienia", "Pomoc skrótów"),
    Language.UKRAINIAN to listOf("Відтворити / пауза", "Наступний трек", "Попередній трек", "Уперед на 5 с", "Назад на 5 с", "Гучніше", "Тихіше", "Перемкнути випадковий порядок", "Змінити режим повтору", "Пошук", "Показати/сховати текст на робочому столі", "Налаштування", "Довідка гарячих клавіш"),
    Language.CZECH to listOf("Přehrát / pozastavit", "Další skladba", "Předchozí skladba", "Vpřed o 5 s", "Zpět o 5 s", "Zvýšit hlasitost", "Snížit hlasitost", "Přepnout náhodné pořadí", "Změnit režim opakování", "Hledat", "Zobrazit/skrýt texty na ploše", "Nastavení", "Nápověda klávesových zkratek"),
    Language.SWEDISH to listOf("Spela / pausa", "Nästa låt", "Föregående låt", "Spola fram 5 s", "Spola bak 5 s", "Höj volymen", "Sänk volymen", "Växla blandning", "Byt upprepningsläge", "Sök", "Visa/dölj låttexter på skrivbordet", "Inställningar", "Kortkommandohjälp"),
    Language.HUNGARIAN to listOf("Lejátszás / szünet", "Következő dal", "Előző dal", "Előre 5 mp", "Vissza 5 mp", "Hangerő növelése", "Hangerő csökkentése", "Véletlen sorrend be/ki", "Ismétlési mód váltása", "Keresés", "Asztali dalszöveg megjelenítése/elrejtése", "Beállítások", "Gyorsbillentyű-súgó"),
).mapValues { (_, rows) -> shortcutActionKeys.zip(rows).toMap() }
