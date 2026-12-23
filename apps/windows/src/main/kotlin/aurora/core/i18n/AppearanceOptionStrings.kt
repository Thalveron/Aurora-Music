package aurora.core.i18n

import aurora.features.library.*

private val appearanceOptionKeys = listOf(
    "Frosted glass", "Classic", "Sakura", "Ocean", "Violet", "Mint",
    "Follow system", "Dark", "Light", "Light blue", "Light pink",
    "Solid", "Cover blur", "Animated blur",
)

internal val appearanceOptionTextKeys: List<String> get() = appearanceOptionKeys

internal val appearanceOptionStrings: Map<Language, Map<String, String>> = mapOf(
    Language.CHINESE to listOf("毛玻璃卡片", "经典主题", "樱花粉", "深海蓝", "紫罗兰", "薄荷绿", "跟随系统", "深色", "浅色", "浅蓝色", "浅粉色", "纯色", "封面模糊", "动态模糊"),
    Language.TRADITIONAL_TW to listOf("毛玻璃卡片", "經典主題", "櫻花粉", "深海藍", "紫羅蘭", "薄荷綠", "跟隨系統", "深色", "淺色", "淺藍色", "淺粉色", "純色", "封面模糊", "動態模糊"),
    Language.TRADITIONAL_HK to listOf("毛玻璃卡片", "經典主題", "櫻花粉", "深海藍", "紫羅蘭", "薄荷綠", "跟隨系統", "深色", "淺色", "淺藍色", "淺粉色", "純色", "封面模糊", "動態模糊"),
    Language.ENGLISH to listOf("Frosted glass", "Classic", "Sakura", "Ocean", "Violet", "Mint", "Follow system", "Dark", "Light", "Light blue", "Light pink", "Solid", "Cover blur", "Animated blur"),
    Language.GERMAN to listOf("Milchglas", "Klassisch", "Sakura", "Ozean", "Violett", "Minze", "Systemeinstellung folgen", "Dunkel", "Hell", "Hellblau", "Hellrosa", "Einfarbig", "Cover-Weichzeichnung", "Animierte Weichzeichnung"),
    Language.FRENCH to listOf("Verre dépoli", "Classique", "Sakura", "Océan", "Violet", "Menthe", "Suivre le système", "Sombre", "Clair", "Bleu clair", "Rose clair", "Uni", "Flou de pochette", "Flou animé"),
    Language.RUSSIAN to listOf("Матовое стекло", "Классическая", "Сакура", "Океан", "Фиолетовая", "Мята", "Как в системе", "Тёмная", "Светлая", "Светло-голубая", "Светло-розовая", "Сплошной", "Размытие обложки", "Анимированное размытие"),
    Language.SPANISH to listOf("Cristal esmerilado", "Clásico", "Sakura", "Océano", "Violeta", "Menta", "Seguir el sistema", "Oscuro", "Claro", "Azul claro", "Rosa claro", "Sólido", "Desenfoque de portada", "Desenfoque animado"),
    Language.PORTUGUESE_PT to listOf("Vidro fosco", "Clássico", "Sakura", "Oceano", "Violeta", "Menta", "Seguir o sistema", "Escuro", "Claro", "Azul-claro", "Rosa-claro", "Sólido", "Desfoque da capa", "Desfoque animado"),
    Language.PORTUGUESE_BR to listOf("Vidro fosco", "Clássico", "Sakura", "Oceano", "Violeta", "Menta", "Seguir o sistema", "Escuro", "Claro", "Azul-claro", "Rosa-claro", "Sólido", "Desfoque da capa", "Desfoque animado"),
    Language.JAPANESE to listOf("すりガラス", "クラシック", "さくら", "オーシャン", "バイオレット", "ミント", "システムに従う", "ダーク", "ライト", "ライトブルー", "ライトピンク", "単色", "カバーぼかし", "アニメーションぼかし"),
    Language.KOREAN to listOf("반투명 유리", "클래식", "사쿠라", "오션", "바이올렛", "민트", "시스템 설정 따르기", "어둡게", "밝게", "연한 파랑", "연한 분홍", "단색", "커버 흐림", "애니메이션 흐림"),
    Language.DUTCH to listOf("Matglas", "Klassiek", "Sakura", "Oceaan", "Violet", "Munt", "Systeem volgen", "Donker", "Licht", "Lichtblauw", "Lichtroze", "Effen", "Hoes vervagen", "Geanimeerd vervagen"),
    Language.ITALIAN to listOf("Vetro smerigliato", "Classico", "Sakura", "Oceano", "Viola", "Menta", "Segui il sistema", "Scuro", "Chiaro", "Azzurro", "Rosa chiaro", "Tinta unita", "Sfocatura copertina", "Sfocatura animata"),
    Language.POLISH to listOf("Szkło matowe", "Klasyczny", "Sakura", "Ocean", "Fiolet", "Mięta", "Zgodnie z systemem", "Ciemny", "Jasny", "Jasnoniebieski", "Jasnoróżowy", "Jednolity", "Rozmycie okładki", "Animowane rozmycie"),
    Language.UKRAINIAN to listOf("Матове скло", "Класична", "Сакура", "Океан", "Фіолетова", "М'ята", "Як у системі", "Темна", "Світла", "Світло-блакитна", "Світло-рожева", "Суцільний", "Розмиття обкладинки", "Анімоване розмиття"),
    Language.CZECH to listOf("Matné sklo", "Klasický", "Sakura", "Oceán", "Fialový", "Máta", "Podle systému", "Tmavý", "Světlý", "Světle modrá", "Světle růžová", "Jednolitý", "Rozostření obalu", "Animované rozostření"),
    Language.SWEDISH to listOf("Frostat glas", "Klassisk", "Sakura", "Ocean", "Violett", "Mint", "Följ systemet", "Mörk", "Ljus", "Ljusblå", "Ljusrosa", "Enfärgad", "Omslagsoskärpa", "Animerad oskärpa"),
    Language.HUNGARIAN to listOf("Matt üveg", "Klasszikus", "Sakura", "Óceán", "Ibolya", "Mentha", "Rendszer követése", "Sötét", "Világos", "Világoskék", "Világosrózsaszín", "Egyszínű", "Borító elmosása", "Animált elmosás"),
).mapValues { (_, rows) -> appearanceOptionKeys.zip(rows).toMap() }
