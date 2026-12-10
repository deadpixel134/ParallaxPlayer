using StereoKit;
using static ParallaxPlayer.PanelTone;
using static ParallaxPlayer.PanelType;

namespace ParallaxPlayer;

internal sealed partial class Panel
{
    int QueuePageSize => Math.Max(1, (surface.QueueHeight - 432) / 80);
    int SavedPageSize => Math.Max(1, (surface.NavHeight - 575) / 59);
    int queuePage, savedPage, trashPage;
    Guid? queueFocus;
    string playlistName = "";
    bool replaceSuggestedName, shifted;
    bool koreanKeys = OperatingSystem.IsAndroid();
    string nameStrokes = "", namePrefix = "";
    MediaLibrary.RecycleConfirmation? trashConfirmation;
    Task<bool>? playlistWork;
    Task<int>? appendWork;
    Task<IReadOnlyList<RecycleResult>>? trashWork;
    string queueStatus = "", libraryStatus = "";

    void QueueWings(PlayerSession player)
    {
        var store = player.Library.Playlists;
        var queue = store.Current;
        if (queueFocus is { } focus && !queue.Any(item => item.Id == focus)) queueFocus = null;
        queuePage = Math.Clamp(queuePage, 0, Math.Max(0, (queue.Count - 1) / QueuePageSize));

        int x = surface.QueueX + 32, w = surface.QueueWidth - 64, top = surface.QueueY;
        int extra = surface.QueueHeight - PanelSurface.LibraryHeight;
        int footer = top + surface.QueueHeight - 84;
        surface.Wing(surface.QueueX, top, surface.QueueWidth, surface.QueueHeight);
        surface.Text("현재 재생목록", x, top + 48, w - 84, Section);
        surface.Text($"{queue.Count}개", x+w-84, top + 48, 84, Small, right: true);
        surface.Rule(x, top + 86, w);
        surface.DropArea(x, top + 109, w, 59, 442 + extra);

        var visible = queue.Skip(queuePage * QueuePageSize).Take(QueuePageSize).ToArray();
        for (int index = 0; index < visible.Length; index++)
        {
            var entry = visible[index];
            bool active = player.CurrentQueueId == entry.Id;
            surface.QueueRow($"queue-entry-{index}", queuePage * QueuePageSize + index + 1,
                MediaLibrary.DisplayName(entry.Path), x, top + 187 + index * 80, w, queueFocus == entry.Id, active, thumbnails.Find(entry.Path),
                () => queueFocus = entry.Id);
        }
        if (queue.Count == 0)
            surface.Text("재생할 영상이 없습니다", x, top + 222, w, Small);
        if (queue.Count > QueuePageSize)
        {
            surface.Button("queue-page-prev", "이전", x, top + 508 + extra, 96, 47, queuePage == 0 ? null : () => queuePage--, type: Small);
            surface.Text($"{queuePage + 1} / {(queue.Count + QueuePageSize - 1) / QueuePageSize}",
                x+106, top + 532 + extra, w-212, Small, center: true);
            surface.Button("queue-page-next", "다음", x+w-96, top + 508 + extra, 96, 47,
                (queuePage + 1) * QueuePageSize < queue.Count ? () => queuePage++ : null, type: Small);
        }

        surface.Rule(x, top + 568 + extra, w);
        int centerX = x + w / 2, spacing = w / 4;
        int centerY = top + 614 + extra;
        const int sideSize = 62, playSize = 76;
        surface.Tool("queue-previous", Symbols.Prev, "이전 영상", centerX - spacing - sideSize / 2, centerY - sideSize / 2,
            player.CurrentQueueId.HasValue ? () => RunQueue(player.PlayPrevious) : null, size: sideSize);
        surface.Tool("queue-play", Symbols.Play, "재생목록 재생", centerX - playSize / 2, centerY - playSize / 2,
            queue.Count == 0 ? null : () => RunQueue(() => player.PlayQueue(queueFocus)), primary: true, size: playSize);
        surface.Tool("queue-next", Symbols.Next, "다음 영상", centerX + spacing - sideSize / 2, centerY - sideSize / 2,
            player.CurrentQueueId.HasValue ? () => RunQueue(player.PlayNext) : null, size: sideSize);
        surface.Tool("queue-name",Symbols.Save,"재생목록 저장",x,footer,
            queue.Count>0 && playlistWork is null ? () => StartNaming(store.Saved) : null);
        surface.Tool("queue-remove",Symbols.Remove,"선택 항목 빼기",x+67,footer,queueFocus is { } id ? () =>
        {
            store.Remove([id]);
            queueFocus=null;
            queueStatus="항목을 뺐습니다.";
        } : null);
        surface.Text(queueStatus,x+139,footer + 28,w-139,Small,right:true);

        int nav = surface.NavX, ny = surface.NavY;
        surface.Wing(nav, ny, surface.NavWidth, surface.NavHeight);
        surface.LensMark(nav + 26,ny + 22,true);
        surface.Text("Parallax",nav + 117,ny + 48,165,Section);
        surface.Navigation("tab-folder",Symbols.Folder,"파일 탐색기",nav + 14,ny + 116,surface.NavWidth - 28,libraryTab==LibraryTab.Folder,() => SetLibraryTab(LibraryTab.Folder));
        surface.Navigation("tab-recent",Symbols.Recent,"최근 영상",nav + 14,ny + 188,surface.NavWidth - 28,libraryTab==LibraryTab.Recent,() => SetLibraryTab(LibraryTab.Recent));
        surface.Navigation("tab-favorites",Symbols.Star,"즐겨찾기",nav + 14,ny + 260,surface.NavWidth - 28,libraryTab==LibraryTab.Favorites,() => SetLibraryTab(LibraryTab.Favorites));
        surface.Navigation("drives",Symbols.Drives,StorageHome,nav + 14,ny + 332,surface.NavWidth - 28,false,() => OpenDrives(player.Library));
        surface.Rule(nav + 26,ny + 418,244);
        surface.Text("저장한 재생목록",nav + 26,ny + 452,surface.NavWidth - 51,Small);
        var saved = store.Saved;
        savedPage = Math.Clamp(savedPage, 0, Math.Max(0, (saved.Count - 1) / SavedPageSize));
        var names = saved.Skip(savedPage * SavedPageSize).Take(SavedPageSize).ToArray();
        for (int index = 0; index < names.Length; index++)
        {
            string name = names[index];
            surface.Button($"saved-{index}", name, nav + 24, ny + 486 + index * 59, surface.NavWidth - 51, 49,
                playlistWork is null ? () =>
                {
                    playlistWork = store.LoadAsync(name);
                    queueFocus = null;
                    queuePage = 0;
                    queueStatus = "재생 목록을 불러오는 중…";
                } : null, type: Small);
        }
        if (names.Length == 0)
            surface.Text("저장한 목록 없음", nav + 26, ny + 511, surface.NavWidth - 51, Small);
        if (saved.Count > SavedPageSize)
        {
            surface.Button("saved-prev", "이전", nav + 18, ny + surface.NavHeight - 83, 120, 46, savedPage > 0 ? () => savedPage-- : null, type: Small);
            surface.Button("saved-next", "다음", nav + 155, ny + surface.NavHeight - 83, 120, 46,
                (savedPage + 1) * SavedPageSize < saved.Count ? () => savedPage++ : null, type: Small);
        }
        surface.DrawMain();
    }

    void RunQueue(Func<bool> play)
    {
        if (play()) Go(Page.Player);
        else queueStatus = "재생할 영상이 없습니다.";
    }

    void AddToQueue(PlayerSession player, string[] paths)
    {
        if (paths.Length == 0) return;
        if (appendWork != null) return;
        appendWork = player.Library.AppendSelectionAsync(paths);
        queueStatus = "추가할 영상 확인 중…";
        libraryStatus = "";
    }

    void StartNaming(IReadOnlyList<string> saved)
    {
        int number = 1;
        while (saved.Contains($"재생 목록 {number}", StringComparer.OrdinalIgnoreCase)) number++;
        playlistName = $"재생 목록 {number}";
        replaceSuggestedName = true;
        nameStrokes = ""; shifted = false;
        queueStatus = "";
        Input.TextReset();
        Go(Page.QueueName);
    }

    void NameQueue(PlayerSession player)
    {
        surface.Text("재생 목록 저장", 35, 48, 620, Title);
        surface.Button("back", "취소", 690, 24, 195, 52, () => Go(Page.Files));
        for (char character = Input.TextConsume(); character != '\0'; character = Input.TextConsume())
        {
            if (!char.IsControl(character)) TypeName(character,false);
        }
        if (Input.Key(Key.Backspace).IsJustActive() && playlistName.Length > 0)
            RemoveNameCharacter();
        surface.Text("같은 이름을 피해서 원하는 이름으로 저장하세요.", 35, 133, 850, Body);
        surface.Text(playlistName.Length == 0 ? "이름 입력" : playlistName, 35, 196, 850, Body);
        surface.Rule(35, 223, 850);
        surface.Button("queue-keyboard", "시스템 키보드", 35, 246, 241, 58, () =>
            Platform.KeyboardShow(true, TextContext.Text));
        surface.Button("queue-save", "저장", 293, 246, 200, 58, () =>
        {
            string name = playlistName.Trim();
            if (player.Library.Playlists.Saved.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                queueStatus = "이미 저장된 이름입니다. 이름을 바꿔 주세요.";
                return;
            }
            playlistWork = SaveQueue(player.Library.Playlists, name);
            queueStatus = "저장하는 중…";
            Go(Page.Files);
        }, playlistName.Trim().Length == 0 ? Normal : Primary);
        surface.Text(queueStatus, 522, 273, 640, Small, warning: true);
        string[] keys = koreanKeys
            ? ["1234567890", shifted ? "ㅃㅉㄸㄲㅆㅛㅕㅑㅒㅖ" : "ㅂㅈㄷㄱㅅㅛㅕㅑㅐㅔ", "ㅁㄴㅇㄹㅎㅗㅓㅏㅣ", "ㅋㅌㅊㅍㅠㅜㅡ"]
            : ["1234567890", "QWERTYUIOP", "ASDFGHJKL", "ZXCVBNM"];
        for (int row = 0; row < keys.Length; row++)
        {
            for (int column = 0; column < keys[row].Length; column++)
            {
                char key = keys[row][column];
                bool rowIsLetter = row > 0;
                surface.Button($"name-letter-{key}", key.ToString(), 35 + column * 105, 337 + row * 68, 92, 59, () =>
                {
                    TypeName(key,koreanKeys && rowIsLetter);
                    shifted=false;
                });
            }
        }
        surface.Button("name-space", "띄어쓰기", 35, 615, 210, 58, () => TypeName(' ',false));
        surface.Button("name-backspace", "지우기", 260, 615, 190, 58, RemoveNameCharacter);
        surface.Button("name-language", koreanKeys ? "영문" : "한글", 465, 615, 175, 58, () =>
        {
            koreanKeys=!koreanKeys; shifted=false; nameStrokes="";
        });
        if(koreanKeys)
            surface.Button("name-shift","쌍자음 · ㅒㅖ",655,615,265,58,() => shifted=!shifted,shifted?Primary:Normal);
    }

    void TypeName(char key,bool compose)
    {
        string current=replaceSuggestedName ? "" : playlistName;
        if(compose)
        {
            if(nameStrokes.Length==0) namePrefix=current;
            string candidate=namePrefix+HangulComposer.Compose(nameStrokes+key);
            if(candidate.Length>75) return;
            nameStrokes+=key;
            playlistName=candidate;
        }
        else
        {
            if(current.Length>=75) return;
            nameStrokes="";
            playlistName=current+key;
        }
        replaceSuggestedName=false;
    }

    void RemoveNameCharacter()
    {
        if (playlistName.Length == 0) return;
        if (nameStrokes.Length>0)
        {
            nameStrokes=nameStrokes[..^1];
            playlistName=namePrefix+HangulComposer.Compose(nameStrokes);
            return;
        }
        var elements = System.Globalization.StringInfo.ParseCombiningCharacters(playlistName);
        playlistName = playlistName[..elements[^1]];
        replaceSuggestedName = false;
    }

    static async Task<bool> SaveQueue(PlaylistStore store, string name)
    {
        await store.SaveAsAsync(name).ConfigureAwait(false);
        return true;
    }

    void ConfirmTrash(PlayerSession player)
    {
        if (trashConfirmation is not { } confirmation) return;
        var trashEntries = confirmation.Entries;
        int folders = trashEntries.Count(entry => entry.IsDirectory);
        surface.Text("휴지통으로 이동", 35, 48, 620, Title, warning: true);
        surface.Button("back", "취소", 690, 24, 195, 52, () => Go(Page.Files));
        surface.Text($"파일 {trashEntries.Count - folders}개 · 폴더 {folders}개", 35, 130, 850, Body);
        if (folders > 0)
            surface.Text("선택한 폴더 전체와 하위 파일·폴더가 함께 이동합니다.", 35, 172, 850, Small, warning: true);
        int line = 0;
        foreach (var entry in trashEntries.Skip(trashPage * 5).Take(5))
        {
            surface.Text($"{(entry.IsDirectory ? "폴더" : "파일")}   {entry.Name}", 35, 226 + line * 47, 850, Small);
            line++;
        }
        Pager(trashPage, trashEntries.Count, 240, 461, next => trashPage = next);
        surface.Button("trash-confirm", "휴지통으로 이동", 35, 565, 311, 64, () =>
        {
            trashWork = player.Library.RecycleAsync(confirmation);
            libraryStatus = "휴지통으로 이동하는 중…";
            Go(Page.Files);
        }, Primary);
        surface.Button("trash-cancel", "취소", 362, 565, 190, 64, () => Go(Page.Files));
    }

    void ReadLibraryWork(PlayerSession player)
    {
        if (appendWork?.IsCompleted == true)
        {
            if (appendWork.IsCompletedSuccessfully)
            {
                int count = appendWork.Result;
                queueStatus = count == 0 ? "추가할 영상이 없습니다." : $"영상 {count}개 추가됨";
                if (count > 0) queuePage = (player.Library.Playlists.Current.Count - 1) / QueuePageSize;
            }
            else queueStatus = appendWork.Exception?.GetBaseException().Message ?? "추가하지 못했습니다.";
            appendWork = null;
        }
        if (playlistWork?.IsCompleted == true)
        {
            queueStatus = playlistWork.IsCompletedSuccessfully && playlistWork.Result ? ""
                : "목록 작업에 실패했습니다.";
            _ = playlistWork.Exception;
            playlistWork = null;
        }
        if (trashWork?.IsCompleted == true)
        {
            if (!trashWork.IsCompletedSuccessfully)
                libraryStatus = "휴지통 작업을 완료하지 못했습니다.";
            else
            {
                var results = trashWork.Result;
                int moved = results.Count(item => item.Status is RecycleStatus.Recycled or RecycleStatus.CoveredByParent);
                libraryStatus = moved == results.Count ? $"선택한 {moved}개 항목을 휴지통으로 이동했습니다."
                    : $"{moved}개 이동 · {results.Count - moved}개 실패 또는 취소";
            }
            _ = trashWork.Exception;
            trashWork = null;
        }
    }
}
