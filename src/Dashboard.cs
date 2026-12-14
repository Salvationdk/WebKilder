namespace WebKilder;

internal record SyncReport(DateTimeOffset Started,DateTimeOffset Finished,bool Cancelled,int Added,int Removed,int Created,int Changed,int Failed);
internal record DashboardSnapshot(bool Running,double Progress,int Films,int Series,int Other,int Published,int Added,int Removed,int Created,int Changed,int Failed,string Message,SyncReport[] History,CategoryCount[] Categories,SubtitleOverview Subtitles,FeedStatus[] Sources,RetryEntry[] RetryQueue,SubtitlePending[] PendingSubtitles,int PendingSubtitleCount,int RetryCount,PendingTitle[] Unpublished,int UnpublishedCount);
internal partial class Engine {
    DateTimeOffset started;
    double percent;
    volatile DashboardSnapshot? dashboard;
    void UpdateDashboard(){
        // Called only by the sync worker or during construction; HTTP readers never enumerate mutable state.
        var pending=UnpublishedTitles();
        dashboard=new(active!=null,percent,state.Catalog.Values.Count(x=>!x.Show&&!x.Other),state.Catalog.Values.Count(x=>x.Show),state.Catalog.Values.Count(x=>!x.Show&&x.Other),state.Paths.Count,added,removed,created,changed,failed,message,state.History.ToArray(),CategoryCounts(),subtitleOverview,state.FeedStatuses.Values.OrderBy(x=>x.Name).ToArray(),state.Retry.Values.OrderBy(x=>x.NextAttempt).ThenBy(x=>x.Id).ToArray(),state.SubtitlePending.Values.OrderBy(x=>x.FirstSeen).ThenBy(x=>x.Title).ToArray(),state.SubtitlePending.Count,state.Retry.Count,pending,pending.Length);
    }
    public object GetDashboard(Settings cfg){
        var all=dashboard!;
        var snapshot=all with {RetryQueue=all.RetryQueue.Take(25).ToArray(),PendingSubtitles=all.PendingSubtitles.Take(25).ToArray(),Unpublished=all.Unpublished.Take(25).ToArray()};
        try{return new { snapshot, folders=LibraryFolders(cfg), folderError="" };}
        catch(InvalidDataException e){return new {snapshot,folders=new Dictionary<string,string>(),folderError=e.Message};}
    }
    internal object GetIssues(string kind,int page){
        var s=dashboard!;
        return kind switch {
            "pending"=>IssuePage(s.Unpublished,page),
            "subtitles"=>IssuePage(s.PendingSubtitles,page),
            "retry"=>IssuePage(s.RetryQueue,page),
            _=>throw new InvalidDataException("Ukendt oversigt.")
        };
    }
    internal static object IssuePage<T>(T[] items,int page){
        const int size=25;
        int pages=Math.Max(1,(items.Length+size-1)/size);
        page=Math.Clamp(page,1,pages);
        return new {items=items.Skip((page-1)*size).Take(size).ToArray(),page,pages,total=items.Length};
    }
    Dictionary<string,string> LibraryFolders(Settings cfg){
        var folders=new Dictionary<string,string>(StringComparer.Ordinal){["Film"]=Folder(cfg.MoviesPath,"Film"),["Serier"]=Folder(cfg.ShowsPath,"Serier"),["Andet"]=Folder(cfg.OtherPath,"Andet")};
        var values=folders.Values.ToArray();
        for(int i=0;i<values.Length;i++)for(int j=i+1;j<values.Length;j++)
            if(string.Equals(values[i],values[j],PathComparison)||Inside(values[i],values[j])||Inside(values[j],values[i]))throw new InvalidDataException("Biblioteksmapper må ikke være ens eller overlappe.");
        return folders;
    }
    static StringComparison PathComparison=>OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal;
    static bool Inside(string path,string parent)=>path.StartsWith(Path.TrimEndingDirectorySeparator(parent)+Path.DirectorySeparatorChar,PathComparison);
    string Folder(string? configured,string name){
        if(string.IsNullOrWhiteSpace(configured))return Path.GetFullPath(Path.Combine(root,name));
        try{
            if(!Path.IsPathFullyQualified(configured.Trim()))throw new InvalidDataException("Brug en absolut sti som Jellyfin kan skrive til.");
            var folder=Path.TrimEndingDirectorySeparator(Path.GetFullPath(configured.Trim()));
            if(string.Equals(folder,Path.GetPathRoot(folder),PathComparison))throw new InvalidDataException("En diskrod kan ikke bruges som bibliotek.");
            return folder;
        }catch(ArgumentException){throw new InvalidDataException("Ugyldig bibliotekssti.");}
    }
    string ResolvePath(Settings cfg,string relative){
        var parts=relative.Split(new[]{Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar},2);
        var folders=LibraryFolders(cfg);
        if(parts.Length!=2||!folders.TryGetValue(parts[0],out var folder)||Path.IsPathRooted(parts[1]))throw new InvalidDataException("Ugyldig bibliotekssti.");
        var file=Path.GetFullPath(Path.Combine(folder,parts[1]));
        if(!Inside(file,folder)||!file.EndsWith(".strm",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Ugyldig STRM-sti.");
        return file;
    }
}
