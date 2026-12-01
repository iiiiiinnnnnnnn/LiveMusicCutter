# LiveMusicCutter

登録した楽曲を配信音声から除去し、効果音やキャラクターの声を残すことを目的としたOBSプラグインです。

C# / .NET 9、C++、TorchSharpを使用しています。

## 必要な環境

- Windows 11 (64bit)
- .NET 9 SDK (x64)
- Visual Studio 2022（C++によるデスクトップ開発、CMakeツール）
- OBS Studio (64bit)

## 1. 楽曲の学習

`/Music/`に除去したい楽曲（WAV、MP3、OGG）を入れます。  
任意で `Effects` フォルダーに残したい効果音やボイスを入れることもできます。

ソリューションと同じフォルダーで以下を実行します。

```powershell
dotnet run --project LiveMusicCutter.Learn -c Release
```

モデル名を入力すると、`Models/モデル名/` に学習結果が保存されます。

## 2. 動作確認

録音した音声を用意し、以下を実行します。  
`sample` は学習時に入力したモデル名に変更してください。  
`test.wav`は録音した音声のパスに変更してください。

```powershell
dotnet run --project LiveMusicCutter.Benchmark -c Release -- sample test.wav --neural --strong
```

処理結果は `artifacts/benchmark/processed.wav` に保存されます。

## 3. OBSへの導入

OBSを終了し、`Build-ObsPlugin.ps1` を実行します。  
ビルドからOBSへのファイル配置まで自動で行います。

OBSのインストール先が異なる場合は、スクリプト冒頭の `$ObsPath` の初期値を変更してください。

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Build-ObsPlugin.ps1
```

インストール時には管理者権限が必要です。

## 4. OBSの設定

 20秒遅延させる場合の例
1. 音声ソースに `Live Music Cutter (Experimental)` フィルターを追加します。
2. `Models/モデル名/` を指定します。
3. 遅延を20秒に設定し、AI、Strong、Neuralを有効にします。
4. OBSの音声設定を48kHz・ステレオにします。
5. 対応する映像ソースに「映像の遅延（非同期）」を追加し、20000msに設定します。

細かい処理設定は `settings.json` から変更できます。

## 注意事項

- 開発中のため、楽曲の完全な除去や長時間の安定動作は保証していません。

## ライセンス

GPL-2.0-or-later（予定）。依存ライブラリは各ライセンスに従います。
