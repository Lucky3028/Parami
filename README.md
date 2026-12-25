# ぱら見

Windows x64 向けのフォルダー画像ビューアです。フォルダー選択後、画像を複数ワーカーで先読みし、デコード済み画像をメモリに保持します。

## 動作環境

- 実行: Windows x64。発行済み EXE は self-contained なので、実行用 .NET の個別インストールは不要です。
- ビルド: Windows x64 と .NET 10 SDK。

## ビルド

`Parami` フォルダーを Windows 側へコピーしたあと、そのフォルダーでターミナルを開いて実行します。

```powershell
dotnet publish .\Parami.csproj --configuration Release --runtime win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
Copy-Item .\scripts\launch.bat .\bin\Release\net10.0-windows\win-x64\publish\launch.bat
```

発行物は次の場所に作成されます。

```text
bin\Release\net10.0-windows\win-x64\publish\
  Parami.exe
  launch.bat (ローカル開発用。Release ZIP には含まれません)
```

## 起動

Windows から直接起動する場合は発行フォルダー内の `Parami.exe` を実行します。WSL 上の発行フォルダーから起動する場合は、発行フォルダーへコピーした `launch.bat` を実行してください。これは EXE を `%LOCALAPPDATA%\Parami` にコピーして Windows 側から起動する開発用スクリプトです。Release ZIP には含まれません。

## 使い方

1. ウィンドウ上端にカーソルを移動し、「フォルダーを開く」を押します。
2. Windows 標準のフォルダー選択ダイアログで画像フォルダーへ移動します。
3. 「フォルダーの選択」を押すと、そのフォルダー直下の画像を表示します。

| 操作 | 動作 |
|---|---|
| 前へ / 次へ | 1 枚移動 |
| 最初 / 最後 | 先頭・末尾へ移動 |
| ← / ↑ / PageUp | 前へ |
| → / ↓ / PageDown | 次へ |
| ホイール上 / 下 | 前 / 次へ |
| Ctrl + ホイール | ズーム (0.2～8 倍) |
| 拡大中に左ドラッグ | 表示位置を移動 |
| F11 または「全画面」 | タスクバーを覆う全画面表示 |
| Esc (全画面中) | 元のウィンドウ表示へ戻る |

上部の操作バーは、カーソルがウィンドウ上端付近にある間だけ表示されます。先頭・末尾では移動が止まり、反対側へは循環しません。

アプリのバージョンは画面下部に表示されます。

## 対応画像

JPEG、PNG、BMP、GIF、TIFF、WDP、JXR を対象にします。フォルダー直下のファイルだけをファイル名順に表示します。実際に読み込める形式は Windows の WIC コーデックに依存します。

画像は幅 2600 px を指定してデコードします。フォルダー選択後、CPU 数に応じて 2～8 個のワーカーで全画像をバックグラウンド読み込みします。先読み状況は画面下に表示されます。

## 性能と制約

- 全画像のデコード結果をアプリ終了またはフォルダー切り替えまでメモリに保持します。メモリ上限はないため、大量・高解像度画像では RAM を多く使います。
- 破損・アクセス不能な画像は先読みを続け、表示時にエラーを示します。
- 画像フォルダー自体が `\\wsl$`、`\\wsl.localhost`、ネットワーク共有上にある場合、Windows からのファイルアクセスが遅くなることがあります。画像も `C:\` などローカル Windows ドライブへ置くと改善する場合があります。ランチャーがローカルへコピーするのはアプリ EXE だけです。
- WPF の GPU 利用は主に描画向けです。画像デコードやストレージ読み込みの待ち時間を GPU で解消するものではありません。

## 設計書

- [要件定義](docs/01-requirements.md)
- [基本設計](docs/02-basic-design.md)
- [詳細設計](docs/03-detailed-design.md)

## CI/CD

GitHub Actions の CI は `main` への push と `main` 向け pull request で format/style 検査、Release ビルド、workflow のセキュリティ lint、Gitleaks による履歴を含む secret 検査を実行します。CD は `v` で始まるタグの push で CI を呼び出し、成功後に Windows x64 の発行物を含む ZIP を GitHub Release に公開して、SLSA build provenance を付与します。Release は immutable に設定済みで、公開後はタグや asset を変更・削除できません。

```sh
gh attestation verify Parami-v1.2.3-win-x64.zip --repo Lucky3028/Parami
gh release verify v1.2.3 --repo Lucky3028/Parami
```
