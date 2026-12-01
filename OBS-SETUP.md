# OBS 接続テスト (v0.6.1)

音声処理エンジン、学習モデル、settings.json は v0.6 のままです。既存の Music/Models/Effects は維持してください。

## 1. 生入力の確認

```cmd
dotnet run --project LiveMusicCutter.Plugin -c Release
dotnet run --project LiveMusicCutter.Plugin -c Release -- ippou 0 1 20 --neural --strong
```

0 と 1 は例です。入力は実機をつないだ録音デバイス、出力は VB-CABLE の CABLE Input を指定し、OBS では CABLE Output を音声入力キャプチャに指定します。実機の元音声を二重に配信しないでください。起動後約20秒無音となります。missed/dropped が増えないか確認します。VB-CABLE 経由では別デバイスのクロック差や追加遅延があるため、映像との同期は実測が必要です。

## 2. ネイティブプラグインのビルド

Visual Studio 2022 の「C++によるデスクトップ開発」、Windows SDK、CMake 3.30.x、Git、.NET 9 x64 SDK が必要です。ソリューションのルートで Developer Command Prompt から実行します。

```cmd
powershell -NoProfile -ExecutionPolicy Bypass -File Build-ObsPlugin.ps1
```

OBS 公式テンプレートを取得し、その buildspec の OBS SDK を使います。取得時点の SDK バージョンとインストール済み OBS の互換性は確認してください。参照時のテンプレートは OBS 31.1.1 を使用していました。既存 SDK を使う場合は `-ObsSdk "C:\path\to\sdk"` を追加できます。

`artifacts\obs-package` の `obs-plugins` と `data` を、OBS を終了してから OBS インストールフォルダーへマージします。既に同じプラグインが入っていればバックアップして差し替えます。

OBS で 48kHz/ステレオを選択。実機音声のフィルターに Live Music Cutter (Experimental) を追加、Model folder に `Models\ippou` の絶対パス、Audio delay に 20、AI match confirmation / Neural separation / Strong suppression をオンにします。モデルフォルダーの settings.json が共通設定より優先されます。

映像は対応する非同期映像遅延フィルターで 20000ms、マイクなどは別途同じ遅延を実現できる場合に合わせます。OBS 標準の同期オフセットだけで20秒遅延できるとは限りません。まずマイクなしのローカル録画で音と映像を確認します。OBS 自体の配信遅延は不要です。起動時、未設定、処理期限切れのブロックは無音、未検出時は原音となります。

## 未検証事項

Windows/OBS SDK/.NET SDK が作成環境にないため、ビルドスクリプト、ネイティブ DLL、OBS の実動作は未検証です。公式テンプレートの将来変更にも影響されます。長時間配信、音飛び、遅延、誤検出、除去漏れの検証が必要です。配信権利は別途確認してください。
