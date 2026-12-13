static class Icons
{
    static readonly (string Icon,string[] Words)[] groups=[
        ("wanted",["wanted","police","criminal","cops","crime","fahndung"]),("strength",["strength","muscle"]),
        ("cardio",["cardio","stamina"]),("focus",["focus","aim","weapon","ammo","rifle"]),
        ("fuel",["fuel","petrol"]),("shield",["god mode","godmode","invincib","armour","armor"]),
        ("health",["health","heal","revive"]),("car",["vehicle","driving","drive","repair","engine","wheels","paint","horn"]),
        ("pin",["teleport","location","waypoint"]),("camera",["freecam","camera","visual","photo"]),
        ("world",["weather","world","time of day"]),("person",["npc","wardrobe","player","jason","lucia","ped "])
    ];
    public static string TrainerIcon(string row,string page)
    {
        foreach(string text in new[]{row,page})
            foreach(var group in groups)
                if(group.Words.Any(w=>text.Contains(w,StringComparison.OrdinalIgnoreCase))) return group.Icon;
        return "trainer";
    }
    static readonly Dictionary<string,string> images=new();
    public static string Data(string icon)
    {
        lock(images) {
            if(!images.TryGetValue(icon,out var data)) {
                string path=Path.Combine(AppContext.BaseDirectory,"..","images",icon+"@2x.png");
                images[icon]=data="data:image/png;base64,"+Convert.ToBase64String(File.ReadAllBytes(path));
            }
            return data;
        }
    }
}
