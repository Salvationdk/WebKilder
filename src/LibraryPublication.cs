namespace WebKilder;
internal record FolderAudit(string Kind,string Path,bool Exists,bool? Writable,int? StrmFiles,string Error);
internal partial class Engine{
    volatile FolderAudit[] libraryAudit=[];
    internal static bool IsDirectCatalogEntry(Entry e){
        return e.Id.StartsWith("mp",StringComparison.Ordinal)
            &&(!e.Show||e.Season>=0&&e.Episode>=0)
            &&Uri.TryCreate(e.Url,UriKind.Absolute,out var uri)
            &&uri.Scheme=="https"&&uri.IsDefaultPort&&uri.UserInfo==""
            &&uri.AbsolutePath.EndsWith(".mp4",StringComparison.OrdinalIgnoreCase);
    }
    internal void PublishCatalogEntries(Settings cfg,IEnumerable<Entry> entries,CancellationToken ct){
        foreach(var e in entries){
            ct.ThrowIfCancellationRequested();
            if(!IsDirectCatalogEntry(e)||!(e.Show?cfg.Shows:e.Other?cfg.Other:cfg.Movies)||!Matches(CategoryOf(e),cfg))continue;
            var id=e.Id+(e.Season>=0?$"-{e.Season}-{e.Episode}":"");
            try{
                if(state.Paths.TryGetValue(id,out var relative)&&File.Exists(ResolvePath(cfg,relative)))continue;
                Publish(cfg,e,CategoryOf(e),e.Season,e.Episode,Source.Check(e.Url).AbsoluteUri,"");
                state.Unverified.Add(e.Id);e.Checked=0;
                message="Katalog → bibliotek · "+e.Title+" · "+created+" nye STRM-filer";
            }catch(Exception ex) when(!ct.IsCancellationRequested){
                last=Source.Error(ex);failed++;RememberFailure(e,last);
            }
        }
    }
    void AuditLibraries(Settings cfg,bool writeTest){
        var rows=new List<FolderAudit>();
        Dictionary<string,string> folders;
        try{folders=LibraryFolders(cfg);}catch(Exception ex){libraryAudit=[new("Mapper","",false,null,null,Source.Error(ex))];return;}
        foreach(var (kind,path) in folders){
            bool? writable=null;int? files=null;string error="";
            try{
                if(writeTest){
                    Directory.CreateDirectory(path);
                    var probe=Path.Combine(path,".webkilder-write-"+Guid.NewGuid().ToString("N")+".tmp");
                    try{using(var output=new FileStream(probe,FileMode.CreateNew,FileAccess.Write,FileShare.None)){output.WriteByte(1);}writable=true;}
                    finally{if(File.Exists(probe))File.Delete(probe);}
                }
                files=Directory.Exists(path)?Directory.EnumerateFiles(path,"*.strm",new EnumerationOptions{RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint,IgnoreInaccessible=false}).Count():0;
            }catch(Exception ex){if(writeTest&&writable!=true)writable=false;error=Source.Error(ex);}
            rows.Add(new(kind,path,Directory.Exists(path),writable,files,error));
        }
        libraryAudit=rows.ToArray();
    }
}
