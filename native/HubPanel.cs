using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

internal sealed partial class NativePanel
{
    CancellationTokenSource search;
    string hubStatus="";
    Packages[] results=Array.Empty<Packages>();
    readonly List<Packages> updates=new List<Packages>();

    async void CheckWeights()
    {
        var sources=Packages.Models.Where(m=>m.Installed).Select(m=>m.Tracked).Where(x=>x!=null);
        foreach(var group in sources.GroupBy(x=>x.Origin).ToArray())
        {
            try
            {
                var files=await group.First().Files(lifetime.Token);
                if(closing)return;
                foreach(var file in files.Where(f=>group.Any(f.Replaces)))
                {
                    var model=Packages.Resolve(file);
                    if(!model.Installed)updates.Add(model);
                }
                if(window!=null)ShowHub();
            }
            catch(Exception){if(closing)return;} // Offline startup must not block local dictation.
        }
    }

    void ResetHub()
    {
        search?.Cancel();
        hubStatus="";
        results=Array.Empty<Packages>();
        Combo("HubRepos").ItemsSource=null;
        Combo("HubRepos").Visibility=Visibility.Collapsed;
    }

    async void FindHub(string selected=null)
    {
        if(selected==null)ResetHub();
        else search?.Cancel();
        using var request=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        search=request;
        var token=request.Token;
        var query=selected??Input("ModelSearch").Text.Trim();
        results=Array.Empty<Packages>();
        hubStatus="Ищу модели…";
        Models();
        try
        {
            var repo=Hub.Parse(query);
            if(repo==null)
            {
                var ids=await Hub.Search(query,token);
                if(token.IsCancellationRequested)return;
                if(ids.Length==0){hubStatus="На Hugging Face нет моделей распознавания с таким названием.";return;}
                var box=Combo("HubRepos");
                box.ItemsSource=ids;
                box.Visibility=Visibility.Visible;
                box.SelectedIndex=0;
                return;
            }
            var files=await repo.Files(token);
            if(token.IsCancellationRequested)return;
            results=files.Select(Packages.Resolve).GroupBy(m=>m.Id).Select(g=>g.First()).OrderBy(m=>m.Size).ToArray();
            hubStatus=results.Length==0?"Нет совместимых файлов. Нужен TinyASR en-ru-uk.tzf.gz или Whisper ggml-*.bin для русского языка.":
                (repo.Git?"GitHub":"Hugging Face")+" · "+repo.Repo+" · "+results.Length+" · для локального запуска";
        }
        catch(Exception ex)
        {
            if(!token.IsCancellationRequested)hubStatus=ex is IOException?ex.Message:"Не удалось получить каталог. Проверьте подключение и ссылку.";
        }
        finally
        {
            if(search==request)
            {
                search=null;
                if(!closing)Models();
            }
        }
    }

    void ShowHub()
    {
        bool checking=hubStatus=="" && Input("ModelSearch").Text.Trim()=="";
        var items=checking?updates.Where(m=>!m.Installed).ToArray():results;
        string message=checking && items.Length>0?"Доступны обновления моделей · предыдущие версии сохранятся":hubStatus;
        var status=Get<TextBlock>("HubStatus");
        status.Text=message;
        status.Visibility=message==""?Visibility.Collapsed:Visibility.Visible;
        Get<ItemsControl>("HubList").ItemsSource=items.GroupBy(m=>m.Title).Select(group=>{
            var variants=group.ToArray();
            if(!selections.TryGetValue(group.Key,out var m) || !variants.Contains(m))m=variants[0];
            var tile=new Tile{Model=m,Title=m.Title,Variants=variants,Changed=Describe,Enabled=true};
            Describe(tile);
            return VisibleTile(tile);
        }).ToArray();
    }
}
