package aurora.core.i18n

import aurora.features.library.*

private val shortcutSettingsKeys = listOf(
    "Shortcut settings", "Change", "Reset shortcuts", "Open shortcut help",
)

internal val shortcutSettingsTextKeys: List<String> get() = shortcutSettingsKeys

internal val shortcutSettingsStrings: Map<Language, Map<String, String>> = mapOf(
    Language.CHINESE to listOf("快捷键", "修改", "恢复默认快捷键", "打开快捷键窗口"),
    Language.TRADITIONAL_TW to listOf("快速鍵", "修改", "還原預設快速鍵", "開啟快速鍵視窗"),
    Language.TRADITIONAL_HK to listOf("快捷鍵", "修改", "還原預設快捷鍵", "開啟快捷鍵視窗"),
    Language.ENGLISH to listOf("Shortcuts", "Change", "Reset shortcuts", "Open shortcut help"),
    Language.GERMAN to listOf("Tastenkürzel", "Ändern", "Standard-Tastenkürzel wiederherstellen", "Tastenkürzel-Fenster öffnen"),
    Language.FRENCH to listOf("Raccourcis", "Modifier", "Réinitialiser les raccourcis", "Ouvrir l’aide des raccourcis"),
    Language.RUSSIAN to listOf("Горячие клавиши", "Изменить", "Сбросить горячие клавиши", "Открыть окно горячих клавиш"),
    Language.SPANISH to listOf("Atajos", "Cambiar", "Restablecer atajos", "Abrir ayuda de atajos"),
    Language.PORTUGUESE_PT to listOf("Atalhos", "Alterar", "Repor atalhos", "Abrir janela de atalhos"),
    Language.PORTUGUESE_BR to listOf("Atalhos", "Alterar", "Restaurar atalhos", "Abrir janela de atalhos"),
    Language.JAPANESE to listOf("ショートカット", "変更", "ショートカットをリセット", "ショートカットウィンドウを開く"),
    Language.KOREAN to listOf("단축키", "변경", "단축키 초기화", "단축키 창 열기"),
    Language.DUTCH to listOf("Sneltoetsen", "Wijzigen", "Sneltoetsen herstellen", "Sneltoetsenvenster openen"),
    Language.ITALIAN to listOf("Scorciatoie", "Modifica", "Ripristina scorciatoie", "Apri finestra scorciatoie"),
    Language.POLISH to listOf("Skróty", "Zmień", "Przywróć skróty", "Otwórz okno skrótów"),
    Language.UKRAINIAN to listOf("Гарячі клавіші", "Змінити", "Скинути гарячі клавіші", "Відкрити вікно гарячих клавіш"),
    Language.CZECH to listOf("Klávesové zkratky", "Změnit", "Obnovit zkratky", "Otevřít okno zkratek"),
    Language.SWEDISH to listOf("Kortkommandon", "Ändra", "Återställ kortkommandon", "Öppna kortkommandofönster"),
    Language.HUNGARIAN to listOf("Gyorsbillentyűk", "Módosítás", "Gyorsbillentyűk visszaállítása", "Gyorsbillentyűablak megnyitása"),
).mapValues { (_, rows) -> shortcutSettingsKeys.zip(rows).toMap() }
