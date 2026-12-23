package aurora.core.i18n

import aurora.features.library.*

private val interactionColorKeys = listOf(
    "Interaction colours", "Hover colour",
    "Highlight used while the pointer is over rows, buttons and tabs",
    "Selection colour",
    "Colour for selected rows, tabs and buttons; takes priority over hover",
    "Hover", "Selected", "Reset colours",
)

internal val interactionColorTextKeys: List<String> get() = interactionColorKeys

internal val interactionColorStrings: Map<Language, Map<String, String>> = mapOf(
    Language.CHINESE to listOf("交互颜色", "鼠标悬停颜色", "鼠标经过列表、按钮和页签时使用的高亮色", "点击选中颜色", "选中列表、页签或按钮时使用的颜色；优先于悬停色", "悬停", "选中", "恢复默认颜色"),
    Language.TRADITIONAL_TW to listOf("互動顏色", "滑鼠懸停顏色", "滑鼠經過清單、按鈕和頁籤時使用的高亮色", "點擊選取顏色", "選取清單、頁籤或按鈕時使用的顏色；優先於懸停色", "懸停", "選取", "還原預設顏色"),
    Language.TRADITIONAL_HK to listOf("互動顏色", "滑鼠懸停顏色", "滑鼠經過清單、按鈕及頁籤時使用的高亮色", "點擊選取顏色", "選取清單、頁籤或按鈕時使用的顏色；優先於懸停色", "懸停", "選取", "還原預設顏色"),
    Language.ENGLISH to listOf("Interaction colours", "Hover colour", "Highlight used while the pointer is over rows, buttons and tabs", "Selection colour", "Colour for selected rows, tabs and buttons; takes priority over hover", "Hover", "Selected", "Reset colours"),
    Language.GERMAN to listOf("Interaktionsfarben", "Hover-Farbe", "Hervorhebung, wenn der Zeiger über Zeilen, Schaltflächen und Tabs ist", "Auswahlfarbe", "Farbe für ausgewählte Zeilen, Tabs und Schaltflächen; hat Vorrang vor Hover", "Hover", "Ausgewählt", "Farben zurücksetzen"),
    Language.FRENCH to listOf("Couleurs d’interaction", "Couleur de survol", "Surbrillance lorsque le pointeur est sur des lignes, boutons et onglets", "Couleur de sélection", "Couleur des lignes, onglets et boutons sélectionnés ; prioritaire sur le survol", "Survol", "Sélectionné", "Réinitialiser les couleurs"),
    Language.RUSSIAN to listOf("Цвета взаимодействия", "Цвет наведения", "Подсветка при наведении указателя на строки, кнопки и вкладки", "Цвет выделения", "Цвет выделенных строк, вкладок и кнопок; имеет приоритет над наведением", "Наведение", "Выбрано", "Сбросить цвета"),
    Language.SPANISH to listOf("Colores de interacción", "Color al pasar el cursor", "Resaltado cuando el puntero está sobre filas, botones y pestañas", "Color de selección", "Color de filas, pestañas y botones seleccionados; tiene prioridad sobre el cursor", "Cursor", "Seleccionado", "Restablecer colores"),
    Language.PORTUGUESE_PT to listOf("Cores de interação", "Cor de passagem", "Destaque quando o ponteiro está sobre linhas, botões e separadores", "Cor de seleção", "Cor de linhas, separadores e botões selecionados; tem prioridade sobre a passagem", "Passagem", "Selecionado", "Repor cores"),
    Language.PORTUGUESE_BR to listOf("Cores de interação", "Cor de foco", "Destaque quando o ponteiro está sobre linhas, botões e abas", "Cor de seleção", "Cor de linhas, abas e botões selecionados; tem prioridade sobre o foco", "Foco", "Selecionado", "Restaurar cores"),
    Language.JAPANESE to listOf("操作の色", "ホバー色", "ポインターが行、ボタン、タブ上にあるときの強調色", "選択色", "選択した行、タブ、ボタンの色。ホバー色より優先されます", "ホバー", "選択中", "色をリセット"),
    Language.KOREAN to listOf("상호작용 색상", "호버 색상", "포인터가 행, 버튼, 탭 위에 있을 때 사용하는 강조 색", "선택 색상", "선택한 행, 탭, 버튼의 색이며 호버보다 우선합니다", "호버", "선택됨", "색상 초기화"),
    Language.DUTCH to listOf("Interactiekleuren", "Hoverkleur", "Markering wanneer de aanwijzer boven rijen, knoppen en tabbladen staat", "Selectiekleur", "Kleur voor geselecteerde rijen, tabbladen en knoppen; gaat voor op hover", "Hover", "Geselecteerd", "Kleuren herstellen"),
    Language.ITALIAN to listOf("Colori di interazione", "Colore al passaggio", "Evidenziazione quando il puntatore è su righe, pulsanti e schede", "Colore di selezione", "Colore di righe, schede e pulsanti selezionati; ha priorità sul passaggio", "Passaggio", "Selezionato", "Ripristina colori"),
    Language.POLISH to listOf("Kolory interakcji", "Kolor najechania", "Wyróżnienie, gdy wskaźnik jest nad wierszami, przyciskami i kartami", "Kolor zaznaczenia", "Kolor zaznaczonych wierszy, kart i przycisków; ma pierwszeństwo przed najechaniem", "Najechanie", "Zaznaczone", "Przywróć kolory"),
    Language.UKRAINIAN to listOf("Кольори взаємодії", "Колір наведення", "Підсвічування, коли вказівник над рядками, кнопками й вкладками", "Колір виділення", "Колір виділених рядків, вкладок і кнопок; має пріоритет над наведенням", "Наведення", "Вибрано", "Скинути кольори"),
    Language.CZECH to listOf("Barvy interakce", "Barva najetí", "Zvýraznění, když je ukazatel nad řádky, tlačítky a kartami", "Barva výběru", "Barva vybraných řádků, karet a tlačítek; má přednost před najetím", "Najetí", "Vybráno", "Obnovit barvy"),
    Language.SWEDISH to listOf("Interaktionsfärger", "Hovringsfärg", "Markering när pekaren är över rader, knappar och flikar", "Markeringsfärg", "Färg för markerade rader, flikar och knappar; har prioritet över hovring", "Hovring", "Markerad", "Återställ färger"),
    Language.HUNGARIAN to listOf("Interakciós színek", "Rámutatási szín", "Kiemelés, amikor a mutató sorok, gombok és lapok fölött van", "Kijelölési szín", "A kijelölt sorok, lapok és gombok színe; elsőbbséget élvez a rámutatással szemben", "Rámutatás", "Kijelölve", "Színek visszaállítása"),
).mapValues { (_, rows) -> interactionColorKeys.zip(rows).toMap() }
