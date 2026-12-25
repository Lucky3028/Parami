# ぱら見 詳細設計

## 1. ソースファイル

| ファイル | 詳細 |
|---|---|
| `App.xaml` | `StartupUri="MainWindow.xaml"` を指定する。 |
| `App.xaml.cs` | `Application` の部分クラス。追加の起動処理は持たない。 |
| `Parami.csproj` | `net10.0-windows`、WPF、Windows クロスターゲティングを有効化。出力アセンブリ名は `Parami`、製品名とタイトルは「ぱら見」。 |
| `MainWindow.xaml` | MainWindow の UI。画像領域、上部自動表示バー、下部ステータス、操作イベントを定義。 |
| `MainWindow.xaml.cs` | UI イベント、画像一覧、並列デコード、キャッシュ、ズーム・パン、全画面処理。 |
| `scripts/build.bat` | `dotnet publish` を実行して単体 EXE を発行し、`scripts/launch.bat` を発行先へコピー。 |
| `scripts/launch.bat` | `Parami.exe` を `%LOCALAPPDATA%\Parami` に新しい場合だけコピーし、起動。 |

## 2. 主要データ

| 名前 | 型 | 説明 |
|---|---|---|
| `ImageExtensions` | `HashSet<string>` | 対象拡張子。大文字・小文字を区別しない。 |
| `_files` | `List<string>` | 選択フォルダー直下の画像パス。ファイル名順。 |
| `_index` | `int` | 表示対象の一覧インデックス。 |
| `_cache` | `Dictionary<string, BitmapSource>` | 読み込み済み画像。パス比較は大文字・小文字を区別しない。 |
| `_pending` | `Dictionary<string, Task<BitmapSource>>` | デコード中タスク。同一パスの重複デコードを避ける。 |
| `_folderVersion` | `int` | フォルダー切り替え世代。旧フォルダーの完了結果を破棄するために使う。 |
| `_selectionVersion` | `int` | 選択画像世代。古い表示要求の完了結果を破棄するために使う。 |
| `_decodeSlots` | `SemaphoreSlim` | 同時デコード数を制限する。上限は CPU 数に応じて 2～8。 |

## 3. 画像読み込み

### 3.1 フォルダー読み込み

`LoadFolderAsync(folder)`:

1. `Directory.EnumerateFiles(folder)` で直下のファイルを取得。
2. `ImageExtensions` で絞り、`StringComparer.OrdinalIgnoreCase` でファイル名順に並べる。
3. フォルダー世代と選択世代を進め、ファイル一覧・キャッシュ・進捗表示を初期化。
4. `WarmFolderCacheAsync` を開始してから `ShowCurrentAsync` を実行。

### 3.2 先読みワーカー

`WarmFolderCacheAsync(folderVersion, files)`:

- `min(DecodeConcurrency, files.Length)` 個の worker を作る。
- 各 worker が次の一覧番号を取得し、`GetImageAsync` を待つ。
- 完了ごとに `CacheStatusText` を更新。
- フォルダー世代が変わった場合は、そのフォルダーの進捗更新を終了。
- 破損・アクセス不能な画像はその画像だけ失敗扱いにし、他ファイルの先読みを継続。

### 3.3 デコード

`Decode(path)`:

- `BitmapImage` を生成。
- `BitmapCacheOption.OnLoad` でストリームをメソッド内で閉じられる状態にする。
- `DecodePixelWidth = 2600` を指定。
- `FileShare.ReadWrite | FileShare.Delete` でファイルを開く。
- `EndInit()` 後に `Freeze()` し、バックグラウンド生成した画像を UI スレッドから利用する。

JPEG / PNG は WIC が指定幅への縮小デコードを行う。他形式のデコード時間は WIC コーデックに依存する。

### 3.4 キャッシュ登録

`GetImageAsync(path)` は次の順に処理する。

1. `_cache` にあれば即時返却。
2. `_pending` にあれば既存タスクを返却。
3. それ以外は `Task.Run` でデコードを開始し `_pending` に登録。
4. 完了時、開始時の `_folderVersion` が現行と一致すれば `_cache` に登録。
5. `_pending` から同じタスクを削除。

キャッシュにサイズ上限はなく、新しいフォルダーを開いたときにクリアする。

## 4. 表示と操作

### 4.1 移動

- `MoveSelectionAsync(direction)` は移動先を `Math.Clamp` で一覧範囲内に制限する。
- `MoveToIndexAsync(index)` がインデックス、ナビゲーションボタン、画像表示を更新する。
- `First_Click` と `Last_Click` はそれぞれ 0 と末尾インデックスへ移動する。
- `PrefetchNeighbors` は存在する前後の画像だけを要求し、一覧端をまたがない。

### 4.2 ズームとパン

- ズーム倍率は 0.2～8.0。
- ホイール 120 単位ごとに 1.2 倍またはその逆数を適用。
- `TransformGroup` に `ScaleTransform` と `TranslateTransform` を設定。
- 倍率 1 以下ではパン位置を 0 に戻す。
- 左ボタン押下時にマウスをキャプチャし、移動量を `TranslateTransform` に反映。
- `ClampPan` は画像が表示領域から完全に外れないよう平行移動量を制限。
- 画像変更時にズームとパンをリセット。

### 4.3 全画面

- `MonitorFromWindow` と `GetMonitorInfoW` で現在モニターの矩形を取得。
- `GetWindowRect` で元の位置を保存。
- 全画面へ入るときは `WindowStyle=None`、`ResizeMode=NoResize`、最前面化の後 `SetWindowPos` でモニター全体へ配置。
- 戻るときは元の WindowStyle、ResizeMode、Topmost、WindowState と保存矩形を復元。

### 4.4 操作一覧

| 入力 | 動作 |
|---|---|
| 前へ / 次へ | 一覧を 1 枚移動 |
| 最初 / 最後 | 一覧の先頭・末尾へ移動 |
| ←、↑、PageUp | 前へ |
| →、↓、PageDown | 次へ |
| ホイール上 | 前へ |
| ホイール下 | 次へ |
| Ctrl + ホイール | ズーム |
| 拡大中に左ドラッグ | パン |
| F11 | 全画面の切り替え |
| Esc (全画面中) | ウィンドウ表示に戻る |
| ウィンドウ上端へポインター移動 | 上部操作バー表示 |

## 5. 既知の制約

- すべてのデコード済み画像を保持するため、大量・高解像度画像では RAM 使用量が大きい。
- 先読み対象は選択したフォルダー直下のみ。
- 読み込み中にフォルダーを変更すると旧世代の結果はキャッシュしないが、既に開始したデコード処理自体は完了まで走る。
- `DecodePixelWidth` は 2600 固定で、モニター解像度やズーム倍率に応じて変更しない。
- WSL/ネットワーク/低速ストレージ上の画像 I/O はアプリ内スレッド数だけでは解消できない。
