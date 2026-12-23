package aurora.core.i18n

import aurora.features.library.*

private val playerLyricKeys = listOf(
    "Player lyrics", "Lyric font size", "Lyric line spacing", "Player lyric colours",
    "Sung", "Unsung", "Live preview", "Sung lyric", "Current lyric", "Unsung lyric",
    "Reset player lyrics", "Reset",
)

internal val playerLyricTextKeys: List<String> get() = playerLyricKeys

internal val playerLyricStrings: Map<Language, Map<String, String>> = mapOf(
    Language.CHINESE to listOf("播放器歌词", "歌词字号", "歌词行间距", "播放器歌词颜色", "已唱", "未唱", "实时预览", "已唱歌词", "正在播放", "未唱歌词", "恢复播放器歌词默认设置", "恢复默认"),
    Language.TRADITIONAL_TW to listOf("播放器歌詞", "歌詞字級", "歌詞行距", "播放器歌詞顏色", "已唱", "未唱", "即時預覽", "已唱歌詞", "正在播放", "未唱歌詞", "還原播放器歌詞預設設定", "還原預設"),
    Language.TRADITIONAL_HK to listOf("播放器歌詞", "歌詞字級", "歌詞行距", "播放器歌詞顏色", "已唱", "未唱", "即時預覽", "已唱歌詞", "正在播放", "未唱歌詞", "還原播放器歌詞預設設定", "還原預設"),
    Language.ENGLISH to listOf("Player lyrics", "Lyric font size", "Lyric line spacing", "Player lyric colours", "Sung", "Unsung", "Live preview", "Sung lyric", "Current lyric", "Unsung lyric", "Reset player lyrics", "Reset"),
    Language.GERMAN to listOf("Player-Liedtexte", "Liedtext-Schriftgröße", "Zeilenabstand der Liedtexte", "Farben der Player-Liedtexte", "Gesungen", "Ungesungen", "Livevorschau", "Gesungene Zeile", "Aktuelle Zeile", "Ungesungene Zeile", "Player-Liedtexte zurücksetzen", "Zurücksetzen"),
    Language.FRENCH to listOf("Paroles du lecteur", "Taille des paroles", "Interligne des paroles", "Couleurs des paroles du lecteur", "Chanté", "Non chanté", "Aperçu en direct", "Ligne chantée", "Ligne actuelle", "Ligne non chantée", "Réinitialiser les paroles du lecteur", "Réinitialiser"),
    Language.RUSSIAN to listOf("Тексты в плеере", "Размер текста", "Межстрочный интервал", "Цвета текста в плеере", "Пропето", "Не пропето", "Предпросмотр", "Пропетая строка", "Текущая строка", "Непропетая строка", "Сбросить текст в плеере", "Сбросить"),
    Language.SPANISH to listOf("Letras del reproductor", "Tamaño de letra", "Interlineado de letras", "Colores de letras del reproductor", "Cantado", "Sin cantar", "Vista previa", "Línea cantada", "Línea actual", "Línea sin cantar", "Restablecer letras del reproductor", "Restablecer"),
    Language.PORTUGUESE_PT to listOf("Letras do leitor", "Tamanho da letra", "Espaçamento entre linhas", "Cores das letras do leitor", "Cantado", "Não cantado", "Pré-visualização", "Linha cantada", "Linha atual", "Linha não cantada", "Repor letras do leitor", "Repor"),
    Language.PORTUGUESE_BR to listOf("Letras do player", "Tamanho da letra", "Espaçamento entre linhas", "Cores das letras do player", "Cantado", "Não cantado", "Pré-visualização", "Linha cantada", "Linha atual", "Linha não cantada", "Restaurar letras do player", "Restaurar"),
    Language.JAPANESE to listOf("プレイヤー歌詞", "歌詞の文字サイズ", "歌詞の行間", "プレイヤー歌詞の色", "歌唱済み", "未歌唱", "ライブプレビュー", "歌唱済みの行", "現在の行", "未歌唱の行", "プレイヤー歌詞をリセット", "リセット"),
    Language.KOREAN to listOf("플레이어 가사", "가사 글자 크기", "가사 줄 간격", "플레이어 가사 색상", "재생됨", "재생 전", "실시간 미리보기", "재생된 가사", "현재 가사", "재생 전 가사", "플레이어 가사 초기화", "초기화"),
    Language.DUTCH to listOf("Songteksten in speler", "Lettergrootte songtekst", "Regelafstand songtekst", "Kleuren songtekst in speler", "Gezongen", "Niet gezongen", "Livevoorbeeld", "Gezongen regel", "Huidige regel", "Niet-gezongen regel", "Songteksten in speler herstellen", "Herstellen"),
    Language.ITALIAN to listOf("Testi del lettore", "Dimensione testo", "Interlinea dei testi", "Colori dei testi del lettore", "Cantato", "Non cantato", "Anteprima dal vivo", "Riga cantata", "Riga corrente", "Riga non cantata", "Ripristina testi del lettore", "Ripristina"),
    Language.POLISH to listOf("Teksty w odtwarzaczu", "Rozmiar tekstu", "Odstęp między wierszami", "Kolory tekstów w odtwarzaczu", "Zaśpiewane", "Niezaśpiewane", "Podgląd na żywo", "Zaśpiewany wers", "Bieżący wers", "Niezaśpiewany wers", "Przywróć teksty w odtwarzaczu", "Przywróć"),
    Language.UKRAINIAN to listOf("Тексти в плеєрі", "Розмір тексту", "Міжрядковий інтервал", "Кольори тексту в плеєрі", "Заспівано", "Не заспівано", "Попередній перегляд", "Заспіваний рядок", "Поточний рядок", "Незаспіваний рядок", "Скинути тексти в плеєрі", "Скинути"),
    Language.CZECH to listOf("Texty v přehrávači", "Velikost textu", "Řádkování textů", "Barvy textů v přehrávači", "Ozpíváno", "Neozpíváno", "Živý náhled", "Ozpívaný řádek", "Aktuální řádek", "Neozpívaný řádek", "Obnovit texty v přehrávači", "Obnovit"),
    Language.SWEDISH to listOf("Låttexter i spelaren", "Textstorlek", "Radavstånd för låttexter", "Färger för låttexter i spelaren", "Sjunget", "Inte sjunget", "Liveförhandsvisning", "Sjunget rad", "Aktuell rad", "Inte sjunget rad", "Återställ låttexter i spelaren", "Återställ"),
    Language.HUNGARIAN to listOf("Lejátszó dalszövegei", "Dalszöveg betűmérete", "Dalszöveg sormagassága", "Lejátszó dalszövegszínei", "Elénekelt", "Nem énekelt", "Élő előnézet", "Elénekelt sor", "Aktuális sor", "Nem énekelt sor", "Lejátszó dalszövegeinek visszaállítása", "Visszaállítás"),
).mapValues { (_, rows) -> playerLyricKeys.zip(rows).toMap() }
