package aurora.core.i18n

import aurora.features.library.*

private val shortcutDialogKeys = listOf(
    "Switch to sidebar page %d", "Change shortcut: ",
    "This key is not supported; try another combo", "Press a regular key as well",
    "Already used by %s", "Press the new shortcut",
    "Supports Ctrl / Alt / Shift with arrows, F1–F12, letters and digits.", "Save",
)

internal val shortcutDialogTextKeys: List<String> get() = shortcutDialogKeys

internal val shortcutDialogStrings: Map<Language, Map<String, String>> = mapOf(
    Language.CHINESE to listOf("切换到侧边栏第 %d 页", "修改快捷键：", "这个按键不支持，请换一个组合", "请再按一个普通按键", "已被 %s 占用", "请按下新的快捷键组合", "支持 Ctrl / Alt / Shift 与方向键、F1–F12、字母和数字。", "保存"),
    Language.TRADITIONAL_TW to listOf("切換到側邊欄第 %d 頁", "修改快速鍵：", "這個按鍵不支援，請換一個組合", "請再按一個普通按鍵", "已被 %s 占用", "請按下新的快速鍵組合", "支援 Ctrl / Alt / Shift 與方向鍵、F1–F12、字母和數字。", "儲存"),
    Language.TRADITIONAL_HK to listOf("切換至側邊欄第 %d 頁", "修改快捷鍵：", "這個按鍵不支援，請換一個組合", "請再按一個普通按鍵", "已被 %s 佔用", "請按下新的快捷鍵組合", "支援 Ctrl / Alt / Shift 與方向鍵、F1–F12、字母和數字。", "儲存"),
    Language.ENGLISH to listOf("Switch to sidebar page %d", "Change shortcut: ", "This key is not supported; try another combo", "Press a regular key as well", "Already used by %s", "Press the new shortcut", "Supports Ctrl / Alt / Shift with arrows, F1–F12, letters and digits.", "Save"),
    Language.GERMAN to listOf("Zur Seitenleiste, Seite %d", "Tastenkürzel ändern: ", "Diese Taste wird nicht unterstützt; wähle eine andere Kombination", "Drücke zusätzlich eine normale Taste", "Bereits belegt durch %s", "Drücke das neue Tastenkürzel", "Unterstützt Ctrl / Alt / Shift mit Pfeilen, F1–F12, Buchstaben und Ziffern.", "Speichern"),
    Language.FRENCH to listOf("Aller à la page %d de la barre latérale", "Modifier le raccourci : ", "Cette touche n’est pas prise en charge ; essayez une autre combinaison", "Appuyez aussi sur une touche normale", "Déjà utilisé par %s", "Appuyez sur le nouveau raccourci", "Prend en charge Ctrl / Alt / Shift avec flèches, F1–F12, lettres et chiffres.", "Enregistrer"),
    Language.RUSSIAN to listOf("Перейти к странице боковой панели %d", "Изменить сочетание: ", "Эта клавиша не поддерживается; выберите другое сочетание", "Нажмите также обычную клавишу", "Уже используется: %s", "Нажмите новое сочетание", "Поддерживаются Ctrl / Alt / Shift со стрелками, F1–F12, буквы и цифры.", "Сохранить"),
    Language.SPANISH to listOf("Ir a la página %d de la barra lateral", "Cambiar atajo: ", "Esta tecla no es compatible; prueba otra combinación", "Pulsa también una tecla normal", "Ya lo usa %s", "Pulsa el nuevo atajo", "Admite Ctrl / Alt / Shift con flechas, F1–F12, letras y números.", "Guardar"),
    Language.PORTUGUESE_PT to listOf("Ir para a página %d da barra lateral", "Alterar atalho: ", "Esta tecla não é suportada; tente outra combinação", "Prima também uma tecla normal", "Já utilizado por %s", "Prima o novo atalho", "Suporta Ctrl / Alt / Shift com setas, F1–F12, letras e dígitos.", "Guardar"),
    Language.PORTUGUESE_BR to listOf("Ir para a página %d da barra lateral", "Alterar atalho: ", "Esta tecla não é compatível; tente outra combinação", "Pressione também uma tecla normal", "Já usado por %s", "Pressione o novo atalho", "Suporta Ctrl / Alt / Shift com setas, F1–F12, letras e números.", "Salvar"),
    Language.JAPANESE to listOf("サイドバーの %d ページ目へ", "ショートカットを変更: ", "このキーは未対応です。別の組み合わせを試してください", "通常のキーも押してください", "%s で使用中です", "新しいショートカットを押してください", "Ctrl / Alt / Shift と矢印キー、F1–F12、英字、数字に対応します。", "保存"),
    Language.KOREAN to listOf("사이드바 %d번째 페이지로 이동", "단축키 변경: ", "이 키는 지원되지 않습니다. 다른 조합을 사용하세요", "일반 키도 함께 누르세요", "%s에서 이미 사용 중입니다", "새 단축키를 누르세요", "Ctrl / Alt / Shift와 방향키, F1–F12, 문자, 숫자를 지원합니다.", "저장"),
    Language.DUTCH to listOf("Naar zijbalkpagina %d", "Sneltoets wijzigen: ", "Deze toets wordt niet ondersteund; kies een andere combinatie", "Druk ook op een gewone toets", "Al gebruikt door %s", "Druk de nieuwe sneltoets in", "Ondersteunt Ctrl / Alt / Shift met pijlen, F1–F12, letters en cijfers.", "Opslaan"),
    Language.ITALIAN to listOf("Vai alla pagina %d della barra laterale", "Modifica scorciatoia: ", "Questo tasto non è supportato; prova un'altra combinazione", "Premi anche un tasto normale", "Già usato da %s", "Premi la nuova scorciatoia", "Supporta Ctrl / Alt / Shift con frecce, F1–F12, lettere e cifre.", "Salva"),
    Language.POLISH to listOf("Przejdź do strony %d paska bocznego", "Zmień skrót: ", "Ta klawisz nie jest obsługiwany; wybierz inną kombinację", "Naciśnij także zwykły klawisz", "Już używane przez %s", "Naciśnij nowy skrót", "Obsługuje Ctrl / Alt / Shift ze strzałkami, F1–F12, litery i cyfry.", "Zapisz"),
    Language.UKRAINIAN to listOf("Перейти до сторінки бічної панелі %d", "Змінити сполучення: ", "Ця клавіша не підтримується; виберіть інше сполучення", "Натисніть також звичайну клавішу", "Уже використовується: %s", "Натисніть нове сполучення", "Підтримуються Ctrl / Alt / Shift зі стрілками, F1–F12, літери та цифри.", "Зберегти"),
    Language.CZECH to listOf("Přejít na stránku %d postranního panelu", "Změnit zkratku: ", "Tato klávesa není podporována; zkuste jinou kombinaci", "Stiskněte také běžnou klávesu", "Již používá %s", "Stiskněte novou zkratku", "Podporuje Ctrl / Alt / Shift se šipkami, F1–F12, písmena a číslice.", "Uložit"),
    Language.SWEDISH to listOf("Gå till sidofältets sida %d", "Ändra kortkommando: ", "Den här tangenten stöds inte; prova en annan kombination", "Tryck även på en vanlig tangent", "Används redan av %s", "Tryck på det nya kortkommandot", "Stöder Ctrl / Alt / Shift med pilar, F1–F12, bokstäver och siffror.", "Spara"),
    Language.HUNGARIAN to listOf("Ugrás az oldalsáv %d. oldalára", "Gyorsbillentyű módosítása: ", "Ez a billentyű nem támogatott; próbálj más kombinációt", "Nyomj meg egy normál billentyűt is", "Már használja: %s", "Nyomd meg az új gyorsbillentyűt", "Támogatja a Ctrl / Alt / Shift billentyűket nyilakkal, F1–F12, betűk és számok.", "Mentés"),
).mapValues { (_, rows) -> shortcutDialogKeys.zip(rows).toMap() }
