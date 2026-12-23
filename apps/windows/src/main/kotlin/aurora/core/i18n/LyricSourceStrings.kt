package aurora.core.i18n

import aurora.features.library.*

private val lyricSourceKeys = listOf(
    "Lyric sources", "Built-in", "Disabled", "Move lyric source up", "Move lyric source down",
    "Test lyric source", "Edit lyric source", "Delete lyric source", "Add lyric source",
)

internal val lyricSourceTextKeys: List<String> get() = lyricSourceKeys

internal val lyricSourceStrings: Map<Language, Map<String, String>> = mapOf(
    Language.CHINESE to listOf("歌词来源", "内置", "已禁用", "上移歌词来源", "下移歌词来源", "测试歌词来源", "编辑歌词来源", "删除歌词来源", "添加歌词来源"),
    Language.TRADITIONAL_TW to listOf("歌詞來源", "內建", "已停用", "上移歌詞來源", "下移歌詞來源", "測試歌詞來源", "編輯歌詞來源", "刪除歌詞來源", "新增歌詞來源"),
    Language.TRADITIONAL_HK to listOf("歌詞來源", "內置", "已停用", "上移歌詞來源", "下移歌詞來源", "測試歌詞來源", "編輯歌詞來源", "刪除歌詞來源", "新增歌詞來源"),
    Language.ENGLISH to listOf("Lyric sources", "Built-in", "Disabled", "Move lyric source up", "Move lyric source down", "Test lyric source", "Edit lyric source", "Delete lyric source", "Add lyric source"),
    Language.GERMAN to listOf("Liedtextquellen", "Integriert", "Deaktiviert", "Liedtextquelle nach oben", "Liedtextquelle nach unten", "Liedtextquelle testen", "Liedtextquelle bearbeiten", "Liedtextquelle löschen", "Liedtextquelle hinzufügen"),
    Language.FRENCH to listOf("Sources de paroles", "Intégrée", "Désactivée", "Déplacer la source vers le haut", "Déplacer la source vers le bas", "Tester la source de paroles", "Modifier la source de paroles", "Supprimer la source de paroles", "Ajouter une source de paroles"),
    Language.RUSSIAN to listOf("Источники текстов", "Встроенный", "Отключён", "Переместить источник вверх", "Переместить источник вниз", "Проверить источник текстов", "Изменить источник текстов", "Удалить источник текстов", "Добавить источник текстов"),
    Language.SPANISH to listOf("Fuentes de letras", "Integrada", "Desactivada", "Subir fuente de letras", "Bajar fuente de letras", "Probar fuente de letras", "Editar fuente de letras", "Eliminar fuente de letras", "Añadir fuente de letras"),
    Language.PORTUGUESE_PT to listOf("Fontes de letras", "Integrada", "Desativada", "Mover fonte de letras para cima", "Mover fonte de letras para baixo", "Testar fonte de letras", "Editar fonte de letras", "Eliminar fonte de letras", "Adicionar fonte de letras"),
    Language.PORTUGUESE_BR to listOf("Fontes de letras", "Integrada", "Desativada", "Mover fonte de letras para cima", "Mover fonte de letras para baixo", "Testar fonte de letras", "Editar fonte de letras", "Excluir fonte de letras", "Adicionar fonte de letras"),
    Language.JAPANESE to listOf("歌詞ソース", "内蔵", "無効", "歌詞ソースを上へ", "歌詞ソースを下へ", "歌詞ソースをテスト", "歌詞ソースを編集", "歌詞ソースを削除", "歌詞ソースを追加"),
    Language.KOREAN to listOf("가사 소스", "내장", "사용 안 함", "가사 소스 위로 이동", "가사 소스 아래로 이동", "가사 소스 테스트", "가사 소스 편집", "가사 소스 삭제", "가사 소스 추가"),
    Language.DUTCH to listOf("Songtekstbronnen", "Ingebouwd", "Uitgeschakeld", "Songtekstbron omhoog", "Songtekstbron omlaag", "Songtekstbron testen", "Songtekstbron bewerken", "Songtekstbron verwijderen", "Songtekstbron toevoegen"),
    Language.ITALIAN to listOf("Sorgenti dei testi", "Integrata", "Disattivata", "Sposta sorgente su", "Sposta sorgente giù", "Verifica sorgente dei testi", "Modifica sorgente dei testi", "Elimina sorgente dei testi", "Aggiungi sorgente dei testi"),
    Language.POLISH to listOf("Źródła tekstów", "Wbudowane", "Wyłączone", "Przenieś źródło w górę", "Przenieś źródło w dół", "Testuj źródło tekstów", "Edytuj źródło tekstów", "Usuń źródło tekstów", "Dodaj źródło tekstów"),
    Language.UKRAINIAN to listOf("Джерела текстів", "Вбудоване", "Вимкнено", "Перемістити джерело вгору", "Перемістити джерело вниз", "Перевірити джерело текстів", "Редагувати джерело текстів", "Видалити джерело текстів", "Додати джерело текстів"),
    Language.CZECH to listOf("Zdroje textů", "Vestavěný", "Vypnuto", "Posunout zdroj nahoru", "Posunout zdroj dolů", "Otestovat zdroj textů", "Upravit zdroj textů", "Smazat zdroj textů", "Přidat zdroj textů"),
    Language.SWEDISH to listOf("Låttextkällor", "Inbyggd", "Inaktiverad", "Flytta låttextkälla upp", "Flytta låttextkälla ner", "Testa låttextkälla", "Redigera låttextkälla", "Ta bort låttextkälla", "Lägg till låttextkälla"),
    Language.HUNGARIAN to listOf("Dalszövegforrások", "Beépített", "Letiltva", "Dalszövegforrás mozgatása fel", "Dalszövegforrás mozgatása le", "Dalszövegforrás tesztelése", "Dalszövegforrás szerkesztése", "Dalszövegforrás törlése", "Dalszövegforrás hozzáadása"),
).mapValues { (_, rows) -> lyricSourceKeys.zip(rows).toMap() }
