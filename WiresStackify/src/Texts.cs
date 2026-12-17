using System.Collections.Generic;

namespace WiresStackify
{
    // Why nothing moved, in Valheim's languages. Anything else gets English.
    internal static class StackifyTexts
    {
        internal enum Id
        {
            NothingToStack, NowhereToStack, ContainersFull, ContainerFull,
            NothingToRestock, NowhereToRestock, ContainerEmpty, Overencumbered
        }

        internal static string Get(Id id)
        {
            string[] lines;
            if (Localization.instance == null || !Lines.TryGetValue(Localization.instance.GetSelectedLanguage(), out lines))
                lines = Lines["English"];
            return lines[(int)id];
        }

        // in the order of Id
        private static readonly Dictionary<string, string[]> Lines = new Dictionary<string, string[]>
        {
            ["English"] = new[] { "Nothing to stack", "Nowhere to stack to", "Container(s) full", "Container full", "Nothing to restock", "Nowhere to restock from", "Container empty", "You are overencumbered" },
            ["Swedish"] = new[] { "Inget att stapla", "Ingenstans att stapla", "Kistorna är fulla", "Kistan är full", "Inget att fylla på", "Ingenstans att fylla på från", "Kistan är tom", "Du är överlastad" },
            ["French"] = new[] { "Rien à empiler", "Nulle part où empiler", "Coffres pleins", "Coffre plein", "Rien à réapprovisionner", "Nulle part où se réapprovisionner", "Coffre vide", "Vous êtes surchargé" },
            ["Italian"] = new[] { "Niente da accatastare", "Nessun posto dove accatastare", "Scrigni pieni", "Scrigno pieno", "Niente da rifornire", "Nessun posto da cui rifornirsi", "Scrigno vuoto", "Sei sovraccarico" },
            ["German"] = new[] { "Nichts zum Stapeln", "Kein Platz zum Ablegen", "Truhen voll", "Truhe voll", "Nichts zum Auffüllen", "Nichts zum Auffüllen in der Nähe", "Truhe leer", "Du bist überladen" },
            ["Spanish"] = new[] { "Nada que amontonar", "No hay dónde amontonar", "Cofres llenos", "Cofre lleno", "Nada que reponer", "No hay de dónde reponer", "Cofre vacío", "Llevas demasiado peso" },
            ["Russian"] = new[] { "Нечего складывать", "Некуда складывать", "Сундуки заполнены", "Сундук заполнен", "Нечего пополнять", "Неоткуда пополнить", "Сундук пуст", "Вы перегружены" },
            ["Romanian"] = new[] { "Nimic de grupat", "Nu ai unde să grupezi", "Cufere pline", "Cufăr plin", "Nimic de reaprovizionat", "Nu ai de unde să te reaprovizionezi", "Cufăr gol", "Ești supraîncărcat" },
            ["Bulgarian"] = new[] { "Няма какво да се прибере", "Няма къде да се прибере", "Сандъците са пълни", "Сандъкът е пълен", "Няма какво да се допълни", "Няма откъде да се допълни", "Сандъкът е празен", "Претоварен си" },
            ["Macedonian"] = new[] { "Нема што да се складира", "Нема каде да се складира", "Ковчезите се полни", "Ковчегот е полн", "Нема што да се дополни", "Нема од каде да се дополни", "Ковчегот е празен", "Преоптоварен си" },
            ["Finnish"] = new[] { "Ei mitään pinottavaa", "Ei paikkaa, johon pinota", "Arkut ovat täynnä", "Arkku on täynnä", "Ei mitään täydennettävää", "Ei paikkaa, josta täydentää", "Arkku on tyhjä", "Olet ylikuormitettu" },
            ["Danish"] = new[] { "Intet at stakke", "Ingen steder at stakke", "Kisterne er fulde", "Kisten er fuld", "Intet at fylde op", "Ingen steder at fylde op fra", "Kisten er tom", "Du er overlæsset" },
            ["Norwegian"] = new[] { "Ingenting å stable", "Ingen steder å stable", "Kistene er fulle", "Kisten er full", "Ingenting å fylle på", "Ingen steder å fylle på fra", "Kisten er tom", "Du er overlesset" },
            ["Icelandic"] = new[] { "Ekkert til að stafla", "Hvergi hægt að stafla", "Kisturnar eru fullar", "Kistan er full", "Ekkert til að fylla á", "Hvergi hægt að fylla á", "Kistan er tóm", "Þú ert ofhlaðinn" },
            ["Turkish"] = new[] { "Yığılacak bir şey yok", "Yığılacak yer yok", "Sandıklar dolu", "Sandık dolu", "Takviye edilecek bir şey yok", "Takviye alınacak yer yok", "Sandık boş", "Aşırı yüklüsün" },
            ["Lithuanian"] = new[] { "Nėra ką sukrauti", "Nėra kur sukrauti", "Skrynios pilnos", "Skrynia pilna", "Nėra ką papildyti", "Nėra iš kur papildyti", "Skrynia tuščia", "Tu perkrautas" },
            ["Czech"] = new[] { "Není co nahromadit", "Není kam nahromadit", "Truhly jsou plné", "Truhla je plná", "Není co doplnit", "Není odkud doplnit", "Truhla je prázdná", "Jsi přetížen" },
            ["Hungarian"] = new[] { "Nincs mit halmozni", "Nincs hova halmozni", "A ládák megteltek", "A láda megtelt", "Nincs mit feltölteni", "Nincs honnan feltölteni", "A láda üres", "Túlterhelted magad" },
            ["Slovak"] = new[] { "Nie je čo nahromadiť", "Nie je kam nahromadiť", "Truhly sú plné", "Truhla je plná", "Nie je čo doplniť", "Nie je odkiaľ doplniť", "Truhla je prázdna", "Si preťažený" },
            ["Polish"] = new[] { "Nie ma czego odłożyć", "Nie ma gdzie odłożyć", "Skrzynie są pełne", "Skrzynia jest pełna", "Nie ma czego uzupełnić", "Nie ma skąd uzupełnić", "Skrzynia jest pusta", "Przeciążenie" },
            ["Dutch"] = new[] { "Niets om te stapelen", "Nergens om te stapelen", "Kisten zijn vol", "Kist is vol", "Niets om aan te vullen", "Nergens om uit aan te vullen", "Kist is leeg", "Je bent overbeladen" },
            ["Portuguese_European"] = new[] { "Nada para empilhar", "Não há onde empilhar", "Baús cheios", "Baú cheio", "Nada para reabastecer", "Não há de onde reabastecer", "Baú vazio", "Estás sobrecarregado" },
            ["Portuguese_Brazilian"] = new[] { "Nada para agrupar", "Não há onde agrupar", "Baús cheios", "Baú cheio", "Nada para reabastecer", "Não há de onde reabastecer", "Baú vazio", "Você está sobrecarregado" },
            ["Chinese"] = new[] { "没有可堆叠的物品", "没有可堆叠的地方", "箱子都满了", "箱子已满", "没有需要补充的物品", "没有可补充的来源", "箱子是空的", "你超重了" },
            ["Chinese_Trad"] = new[] { "沒有可堆疊的物品", "沒有可堆疊的地方", "箱子都滿了", "箱子已滿", "沒有需要補充的物品", "沒有可補充的來源", "箱子是空的", "你超重了" },
            ["Japanese"] = new[] { "スタックするアイテムがない", "スタックする先がない", "チェストが満杯だ", "このチェストは満杯だ", "補充するアイテムがない", "補充元がない", "チェストは空だ", "重量オーバーだ" },
            ["Korean"] = new[] { "묶을 아이템이 없습니다", "묶어 넣을 곳이 없습니다", "상자들이 가득 찼습니다", "상자가 가득 찼습니다", "보충할 아이템이 없습니다", "보충해 올 곳이 없습니다", "상자가 비었습니다", "짐이 너무 무겁습니다" },
            ["Hindi"] = new[] { "जमा करने को कुछ नहीं", "जमा करने की कोई जगह नहीं", "संदूक भरे हैं", "संदूक भरा है", "भरने को कुछ नहीं", "भरने के लिए कोई स्रोत नहीं", "संदूक खाली है", "आप पर बहुत ज़्यादा बोझ है" },
            ["Thai"] = new[] { "ไม่มีอะไรให้เก็บรวม", "ไม่มีที่ให้เก็บรวม", "กล่องเต็มหมดแล้ว", "กล่องเต็ม", "ไม่มีอะไรให้เติม", "ไม่มีที่ให้หยิบมาเติม", "กล่องว่างเปล่า", "คุณแบกของหนักเกินไป" },
            ["Croatian"] = new[] { "Nema se što složiti", "Nema se kamo složiti", "Škrinje su pune", "Škrinja je puna", "Nema se što nadopuniti", "Nema se odakle nadopuniti", "Škrinja je prazna", "Preopterećen si" },
            ["Georgian"] = new[] { "დასაწყობი არაფერია", "დასაწყობი ადგილი არ არის", "სუნდუკები სავსეა", "სუნდუკი სავსეა", "შესავსები არაფერია", "შესავსებად არსად არის", "სუნდუკი ცარიელია", "ზედმეტად დატვირთული ხართ" },
            ["Greek"] = new[] { "Τίποτα για στοίβαξη", "Δεν υπάρχει πού να στοιβαχτούν", "Τα σεντούκια είναι γεμάτα", "Το σεντούκι είναι γεμάτο", "Τίποτα για αναπλήρωση", "Δεν υπάρχει από πού να αναπληρωθούν", "Το σεντούκι είναι άδειο", "Είστε υπερφορτωμένοι" },
            ["Serbian"] = new[] { "Nema šta da se složi", "Nema gde da se složi", "Kovčezi su puni", "Kovčeg je pun", "Nema šta da se dopuni", "Nema odakle da se dopuni", "Kovčeg je prazan", "Preopterećen si" },
            ["Ukrainian"] = new[] { "Нічого складати", "Нікуди складати", "Скрині повні", "Скриня повна", "Нічого поповнювати", "Нізвідки поповнити", "Скриня порожня", "Ви перевантажені" },
            ["Latvian"] = new[] { "Nav ko sakraut", "Nav kur sakraut", "Kastes ir pilnas", "Kaste ir pilna", "Nav ko papildināt", "Nav no kurienes papildināt", "Kaste ir tukša", "Tu esi pārslogots" },
        };
    }
}
