package aurora.core.i18n

import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*

private val lyricMoreKeys = listOf(
    "Lyric alignment", "Auto-scroll to the current line", "Match lyrics online",
    "Match cover art online", "Desktop lyrics", "Show desktop lyrics", "Lyric colours",
    "Font size", "Lyric lines", "Window background opacity", "Lyric text opacity", "Lock position",
)

internal val lyricMoreTextKeys: List<String> get() = lyricMoreKeys

internal val lyricMoreStrings: Map<Language, Map<String, String>> = mapOf(
    Language.CHINESE to listOf("歌词对齐", "自动滚动到当前句", "在线匹配歌词", "在线匹配封面", "桌面歌词", "显示桌面歌词", "歌词颜色", "字号", "歌词行数", "窗口背景不透明度", "歌词文字不透明度", "锁定位置"),
    Language.TRADITIONAL_TW to listOf("歌詞對齊", "自動捲動到目前句", "線上比對歌詞", "線上比對封面", "桌面歌詞", "顯示桌面歌詞", "歌詞顏色", "字級", "歌詞行數", "視窗背景不透明度", "歌詞文字不透明度", "鎖定位置"),
    Language.TRADITIONAL_HK to listOf("歌詞對齊", "自動捲動至目前句", "線上比對歌詞", "線上比對封面", "桌面歌詞", "顯示桌面歌詞", "歌詞顏色", "字級", "歌詞行數", "視窗背景不透明度", "歌詞文字不透明度", "鎖定位置"),
    Language.ENGLISH to listOf("Lyric alignment", "Auto-scroll to the current line", "Match lyrics online", "Match cover art online", "Desktop lyrics", "Show desktop lyrics", "Lyric colours", "Font size", "Lyric lines", "Window background opacity", "Lyric text opacity", "Lock position"),
    Language.GERMAN to listOf("Liedtext-Ausrichtung", "Automatisch zur aktuellen Zeile scrollen", "Liedtexte online abgleichen", "Cover online abgleichen", "Desktop-Liedtexte", "Desktop-Liedtexte anzeigen", "Liedtextfarben", "Schriftgröße", "Liedtextzeilen", "Hintergrunddeckkraft des Fensters", "Deckkraft des Liedtexts", "Position sperren"),
    Language.FRENCH to listOf("Alignement des paroles", "Défilement automatique vers la ligne actuelle", "Rechercher les paroles en ligne", "Rechercher la pochette en ligne", "Paroles sur le bureau", "Afficher les paroles sur le bureau", "Couleurs des paroles", "Taille de police", "Lignes de paroles", "Opacité du fond de la fenêtre", "Opacité du texte des paroles", "Verrouiller la position"),
    Language.RUSSIAN to listOf("Выравнивание текста", "Автопрокрутка к текущей строке", "Искать текст онлайн", "Искать обложку онлайн", "Текст на рабочем столе", "Показывать текст на рабочем столе", "Цвета текста", "Размер шрифта", "Строки текста", "Непрозрачность фона окна", "Непрозрачность текста", "Заблокировать позицию"),
    Language.SPANISH to listOf("Alineación de letras", "Desplazamiento automático a la línea actual", "Buscar letras en línea", "Buscar carátula en línea", "Letras en el escritorio", "Mostrar letras en el escritorio", "Colores de las letras", "Tamaño de fuente", "Líneas de letra", "Opacidad del fondo de la ventana", "Opacidad del texto de la letra", "Bloquear posición"),
    Language.PORTUGUESE_PT to listOf("Alinhamento das letras", "Deslocamento automático para a linha atual", "Procurar letras online", "Procurar capa online", "Letras no ambiente de trabalho", "Mostrar letras no ambiente de trabalho", "Cores das letras", "Tamanho da letra", "Linhas de letra", "Opacidade do fundo da janela", "Opacidade do texto da letra", "Bloquear posição"),
    Language.PORTUGUESE_BR to listOf("Alinhamento das letras", "Rolagem automática para a linha atual", "Buscar letras online", "Buscar capa online", "Letras na área de trabalho", "Mostrar letras na área de trabalho", "Cores das letras", "Tamanho da fonte", "Linhas de letra", "Opacidade do plano de fundo da janela", "Opacidade do texto da letra", "Bloquear posição"),
    Language.JAPANESE to listOf("歌詞の配置", "現在の行へ自動スクロール", "歌詞をオンライン検索", "カバーをオンライン検索", "デスクトップ歌詞", "デスクトップ歌詞を表示", "歌詞の色", "文字サイズ", "歌詞の行数", "ウィンドウ背景の不透明度", "歌詞テキストの不透明度", "位置を固定"),
    Language.KOREAN to listOf("가사 정렬", "현재 줄로 자동 스크롤", "온라인 가사 찾기", "온라인 커버 찾기", "데스크톱 가사", "데스크톱 가사 표시", "가사 색상", "글자 크기", "가사 줄 수", "창 배경 불투명도", "가사 텍스트 불투명도", "위치 잠금"),
    Language.DUTCH to listOf("Uitlijning songtekst", "Automatisch naar de huidige regel scrollen", "Songteksten online zoeken", "Hoes online zoeken", "Songtekst op bureaublad", "Songtekst op bureaublad tonen", "Kleuren songtekst", "Lettergrootte", "Aantal songtekstregels", "Dekking van vensterachtergrond", "Dekking van songtekst", "Positie vergrendelen"),
    Language.ITALIAN to listOf("Allineamento dei testi", "Scorrimento automatico alla riga corrente", "Cerca testi online", "Cerca copertina online", "Testi sul desktop", "Mostra testi sul desktop", "Colori dei testi", "Dimensione carattere", "Righe di testo", "Opacità dello sfondo della finestra", "Opacità del testo", "Blocca posizione"),
    Language.POLISH to listOf("Wyrównanie tekstu", "Automatyczne przewijanie do bieżącego wersu", "Szukaj tekstów online", "Szukaj okładki online", "Teksty na pulpicie", "Pokaż teksty na pulpicie", "Kolory tekstów", "Rozmiar czcionki", "Liczba wersów", "Krycie tła okna", "Krycie tekstu", "Zablokuj pozycję"),
    Language.UKRAINIAN to listOf("Вирівнювання тексту", "Автопрокручування до поточного рядка", "Шукати текст онлайн", "Шукати обкладинку онлайн", "Текст на робочому столі", "Показувати текст на робочому столі", "Кольори тексту", "Розмір шрифту", "Рядки тексту", "Непрозорість фону вікна", "Непрозорість тексту", "Заблокувати позицію"),
    Language.CZECH to listOf("Zarovnání textů", "Automaticky posouvat na aktuální řádek", "Hledat texty online", "Hledat obal online", "Texty na ploše", "Zobrazit texty na ploše", "Barvy textů", "Velikost písma", "Počet řádků", "Krytí pozadí okna", "Krytí textu", "Uzamknout pozici"),
    Language.SWEDISH to listOf("Textjustering", "Rulla automatiskt till aktuell rad", "Sök låttexter online", "Sök omslag online", "Låttexter på skrivbordet", "Visa låttexter på skrivbordet", "Låttextfärger", "Teckenstorlek", "Antal rader", "Ogenomskinlighet för fönsterbakgrund", "Ogenomskinlighet för låttext", "Lås position"),
    Language.HUNGARIAN to listOf("Dalszöveg igazítása", "Automatikus görgetés az aktuális sorhoz", "Dalszöveg keresése online", "Borító keresése online", "Asztali dalszöveg", "Asztali dalszöveg megjelenítése", "Dalszövegszínek", "Betűméret", "Dalszövegsorok", "Ablak háttér áttetszősége", "Dalszöveg áttetszősége", "Pozíció zárolása"),
).mapValues { (_, rows) -> lyricMoreKeys.zip(rows).toMap() }
