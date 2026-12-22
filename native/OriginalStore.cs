using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;

public static class OriginalStore
{
    const int Chunk=1024*1024;
    const DataProtectionScope Scope=DataProtectionScope.CurrentUser;

    static string ArchivePath(string folder,string id)
    {
        Guid key;
        if(id==null || id.Length!=32 || !Guid.TryParseExact(id,"N",out key))
            throw new ArgumentException("Invalid original ID.",nameof(id));
        return Path.Combine(folder,key.ToString("N")+".original");
    }

    static byte[] Entropy(string id,long index,long length)
    {
        using(var stream=new MemoryStream())
        using(var writer=new BinaryWriter(stream))
        {
            writer.Write(new Guid(id).ToByteArray());
            writer.Write(index);
            writer.Write(length);
            return stream.ToArray();
        }
    }

    static void WriteAtomic(string path,bool overwrite,CancellationToken cancel,Action<FileStream> write)
    {
        cancel.ThrowIfCancellationRequested();
        path=Path.GetFullPath(path);
        string tmp=Path.Combine(Path.GetDirectoryName(path),Guid.NewGuid().ToString("N")+".tmp");
        var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        try
        {
            using(output)
            {
                write(output);
                output.Flush(true);
            }
            cancel.ThrowIfCancellationRequested();
            if(overwrite)File.Replace(tmp,path,null);
            else File.Move(tmp,path);
        }
        catch
        {
            File.Delete(tmp);
            throw;
        }
    }

    public static string Archive(string folder,string source,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        string id=Guid.NewGuid().ToString("N");
        using var input=new BinaryReader(File.OpenRead(source));
        Directory.CreateDirectory(folder);
        WriteAtomic(ArchivePath(folder,id),false,cancel,output=>{
            using var writer=new BinaryWriter(output,System.Text.Encoding.UTF8,true);
            long length=input.BaseStream.Length,remaining=length,index=0;
            writer.Write(length);
            // Even an empty original needs an authenticated record.
            do
            {
                cancel.ThrowIfCancellationRequested();
                int count=(int)Math.Min(Chunk,remaining);
                byte[] plain=count==0 ? new byte[1] : input.ReadBytes(count);
                if(plain.Length<count)throw new EndOfStreamException();
                byte[] blob=ProtectedData.Protect(plain,Entropy(id,index++,length),Scope);
                writer.Write(blob.Length);
                writer.Write(blob);
                remaining-=count;
            }while(remaining>0);
        });
        return id;
    }

    public static void Export(string folder,string id,string destination,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        using var input=new BinaryReader(File.OpenRead(ArchivePath(folder,id)));
        destination=Path.GetFullPath(destination);
        WriteAtomic(destination,File.Exists(destination),cancel,output=>{
            long length=input.ReadInt64(),remaining=length,index=0;
            if(length<0)throw new InvalidDataException();
            do
            {
                cancel.ThrowIfCancellationRequested();
                int count=(int)Math.Min(Chunk,remaining);
                int size=input.ReadInt32();
                if(size<=0 || size>Chunk+65536)throw new InvalidDataException();
                byte[] blob=input.ReadBytes(size);
                if(blob.Length!=size)throw new EndOfStreamException();
                byte[] plain=ProtectedData.Unprotect(blob,Entropy(id,index++,length),Scope);
                if(plain.Length!=Math.Max(1,count))throw new InvalidDataException();
                output.Write(plain,0,count);
                remaining-=count;
            }while(remaining>0);
            if(input.BaseStream.Position!=input.BaseStream.Length)throw new InvalidDataException();
        });
    }

    public static void Delete(string folder,string id)
    {
        File.Delete(ArchivePath(folder,id));
    }

    public static bool Exists(string folder,string id)=>File.Exists(ArchivePath(folder,id));

    public static void Check(string tempDirectory)
    {
        string folder=Path.Combine(tempDirectory,Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string source=Path.Combine(folder,"source"),dest=Path.Combine(folder,"export");
            var data=new byte[Chunk+17];
            new Random(42).NextBytes(data);
            File.WriteAllBytes(source,data);
            string id=Archive(folder,source,CancellationToken.None);
            string path=ArchivePath(folder,id);
            File.WriteAllText(dest,"old");
            Export(folder,id,dest,CancellationToken.None);
            if(!data.SequenceEqual(File.ReadAllBytes(dest)))throw new InvalidDataException("Round trip failed.");

            using(var file=File.OpenWrite(path))file.SetLength(file.Length-1);
            File.WriteAllText(dest,"keep");
            try
            {
                Export(folder,id,dest,CancellationToken.None);
                throw new InvalidOperationException("Accepted truncated archive.");
            }
            catch(EndOfStreamException){}
            if(File.ReadAllText(dest)!="keep")throw new InvalidOperationException("Destination changed.");
            Delete(folder,id);
            if(File.Exists(path))throw new InvalidOperationException("Delete failed.");
        }
        finally {Directory.Delete(folder,true);}
    }
}
