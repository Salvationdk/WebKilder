namespace WebKilder;

internal record CategoryCount(string Name,int Films,int Series,int Other);
internal record SubtitleOverview(int Local,int NotVerified,int Unavailable);
internal partial class Engine {
    CategoryCount[] CategoryCounts()=>state.Catalog.Values.GroupBy(CategoryOf,StringComparer.OrdinalIgnoreCase)
        .Select(g=>new CategoryCount(g.Key,g.Count(e=>!e.Show&&!e.Other),g.Count(e=>e.Show),g.Count(e=>!e.Show&&e.Other)))
        .OrderBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ToArray();
    string CategoryOf(Entry e){
        if(!string.IsNullOrWhiteSpace(e.ResolvedGenre))return Category(e.ResolvedGenre);
        if(!string.IsNullOrWhiteSpace(e.Genre))return Category(e.Genre);
        return genres.TryGetValue(e.Id,out var tags)&&tags.Length>0?Category(tags[0]):"Øvrige";
    }
    SubtitleOverview subtitleOverview=new(0,0,0);
    // Only the sync worker performs disk IO; status polling reads the immutable result.
    void RefreshSubtitleOverview(){
        int local=0,unknown=0,unavailable=0;
        var pending=new Dictionary<string,SubtitlePending>();
        foreach(var (id,path) in state.Paths){
            try{
                var file=state.Locations.GetValueOrDefault(id,Path.Combine(root,path));
                if(!File.Exists(file)){unavailable++;continue;}
                var stem=Path.GetFileNameWithoutExtension(file);
                var dir=Path.GetDirectoryName(file)!;
                if(Directory.EnumerateFiles(dir).Any(f=>Path.GetFileName(f).StartsWith(stem+".",PathComparison)&&IsDanishSidecar(Path.GetFileName(f)[(stem.Length+1)..])))local++;
                else {unknown++;pending[id]=state.SubtitlePending.TryGetValue(id,out var prior)?prior with {Title=stem,LastChecked=Now}:new(stem,Now,Now);}
            }catch(IOException){unavailable++;}catch(UnauthorizedAccessException){unavailable++;}
        }
        state.SubtitlePending=pending;
        subtitleOverview=new(local,unknown,unavailable);
    }
    internal static bool IsDanishSidecar(string path){
        var ext=Path.GetExtension(path);
        if(!new[]{".srt",".vtt",".ass",".ssa",".sub"}.Contains(ext,StringComparer.OrdinalIgnoreCase))return false;
        // Argument is the suffix after the exact media stem and dot.
        var parts=Path.GetFileNameWithoutExtension(path).Split('.');
        var i=parts.Length-1;
        while(i>0&&new[]{"forced","foreign","sdh","hi","default"}.Contains(parts[i],StringComparer.OrdinalIgnoreCase))i--;
        return i==0&&new[]{"da","dan","da-dk","danish"}.Contains(parts[i],StringComparer.OrdinalIgnoreCase);
    }
}
