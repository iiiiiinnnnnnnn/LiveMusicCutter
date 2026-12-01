# v0.6.1 OBS 接続準備

新しいビルド手順は [OBS-SETUP.md](OBS-SETUP.md) を参照してください。除去エンジンは v0.6 と同じです。

## v0.6 実験版: 高頻度検索・設定ファイル

既存の学習済みファイルはそのまま使用します。Music、Models、Effects を残して上書き展開してください。

```cmd
dotnet run --project LiveMusicCutter.Benchmark -c Release -- ippou test.wav --neural --strong
```

ソリューション直下の `settings.json` を編集して再起動すると設定が反映されます。モデル別の設定が必要なら `Models/<モデル名>/settings.json` にコピーしてください。モデル別設定を優先します。C#の再ビルド・モデルの再学習は不要です。

| 設定 | 既定値 | 用途 |
| --- | --- | --- |
| DetectionIntervalMs | 250 | 未検出時の検索間隔（250/500/1000ms） |
| TrackingIntervalMs | 1000 | 検出確定後の解析間隔（検出間隔の整数倍、1000ms以下） |
| BacktrackSeconds | 10 | 過去の解析窓の再検証範囲（0〜20秒） |
| TrackingHoldSeconds | 1.0 | 短時間の未検出時に確定済み曲の位置予測を保持（0〜5秒） |
| LiveDelaySeconds | 20 | 生音声コンソールの既定遅延（10〜60秒、5秒刻み） |
| LocalMatchThreshold | 0.075 | 出力区間の局所一致閾値 |
| SupportMatchThreshold | 0.12 | 1秒単位の裏付け閾値 |

- 5秒解析窓を維持し、未検出時は0.25秒ずつ移動して検索・検証します。確定後は既定で1秒間隔に切り替えることで、ニューラル分離の再計算を抑えます。追跡中に失敗した場合は高速検索へ戻ります。
- 確定時や再検出時には、まだ出力していない最大10秒前の窓を逆順で再検証します。既定では1秒間隔の窓を再処理します。検証に失敗した音声を無条件で抑制することはありません。
- 短い局所区間では0.5秒の特徴量を利用し、窓全体では1秒単位で2区間以上の一致を引き続き必要とします。前後の裏付けがある短い弱一致区間は補間します。
- 推論モデル、学習方法、強抑制のマスク指数はv0.5と同じです。出力は `artifacts/benchmark/processed.wav` と `removed.wav` です。
- 処理負荷が高ければまず DetectionIntervalMs を500にしてください。継続中の漏れがある場合は TrackingIntervalMs を500にして比較できます。局所閾値を下げると誤除去の可能性が上がるので、最後に調整してください。
- 生音声では5秒の解析窓＋遡り秒数＋最低1秒の余裕が必要です。既定の遡り10秒では固定遅延20秒を指定してください。15秒で利用するなら遡りを9秒以下にする必要があります（処理余裕を考慮すると8秒以下を推奨）。OBSネイティブ側は遅延設定が優先されるため、既存フィルターの15秒設定は手動で20秒へ変更してください。映像・マイクも同じ遅延に合わせます。
- 解析窓数、遡り成功数、RTF、最長呼び出し時間を表示します。RTF < 1 は必要条件で、突発的な遅延にも余裕が必要です。

検証範囲: v0.5の実ソースから変更し、窓間隔・保留時間・遡り境界のスケジュールを独立したテストで確認しました。.NET SDK、Windows、OBS SDKがないためC#のビルド、実機WAVの新しい処理結果、RTF、OBS連携は未検証です。BGMの完全除去を保証するものではありません。

## v0.5 実験版: 1秒更新・遡及除去

既存の `reference.lmc`、`model_weights.dat`、`separator_weights.dat` をそのまま使用します。再学習不要です。

```cmd
dotnet run --project LiveMusicCutter.Benchmark -c Release -- ippou test.wav --neural --strong
```

- 5秒の解析窓を維持し、1秒ずつ移動して楽曲の照合・除去を行う。1秒の音声だけで認識する方式ではない。
- 8秒分の入力を保留してから先頭1秒を確定する。新規検出後は、まだ出力していない最大3秒前の解析窓を参照位置の近傍探索と波形予測で再検証する。
- 1秒ごとの参照特徴量による確認を加え、同一曲・同一位置の重なった除去成分は重み付きで合成する。曲が始まる前の無関係な音を一律に除去しない。
- Benchmarkの外部WAV処理とPluginのLiveEngineに共通のBufferedMusicCutterを使用する。Benchmarkは元と同じ長さで保存し、15秒の無音を追加しない。
- OBS側の固定遅延は既定の15秒のまま。8秒の入力後に確定した1秒を、入力時刻から15秒後に出力する。旧バッファと同様に期限に間に合わない部分は無音。OBSフィルターにNeural/Strongの設定も追加した（C++側の再ビルドが必要）。
- v0.4相当の5秒固定ブロック比較は `--legacy-blocks` を追加。出力先は従来通りなので上書きに注意。

検証範囲: 提供された実機録音と参照曲1曲を使用した独立したPythonのスペクトル照合実験では、最初に正しい候補を得た解析窓の開始位置が40秒から36秒になった。これは窓単位の候補検出であり、実機でのBGM除去開始時刻やC#の学習済みモデルを含む結果ではない。C#/.NET 9 SDK、Windows、OBSの実行環境がないため、ビルドと最終出力、8曲登録時の処理速度は未検証。重なった窓の再計算によって処理量が増えるため、RTF < 1 を確認すること。15秒バッファは処理速度不足そのものを解決しない。

## v0.4 実験版: 参照音源付きニューラル分離

今回の分離モデルは、登録楽曲と混合音の周波数成分・倍音の強さ・時間方向の変化を入力して、残す音の振幅マスクを学習します。従来の照合モデル（model_weights.dat）とは独立した TorchSharp モデルです。従来の通常／強抑制モードも残しています。

### 既存モデルの追加学習

既存の Music、Models は削除せずに上書き展開します。以下は既存の ippou を利用する場合です。

```powershell
dotnet run --project LiveMusicCutter.Learn -c Release -- --separator ippou
```

`Models/ippou/separator_weights.dat` が新しく生成されます。既存の reference.lmc と model_weights.dat は変更しません。任意で `Effects/` に、BGMを含まないボイス・効果音（WAV/MP3/OGG、2秒以上、使用許諾のある素材）を入れてから学習すると、その音源も保持対象の例として利用します。空の場合は別の登録曲の区間を保持音源の代用にします。新規モデルの通常学習でも分離モデルが生成されます。Pythonは不要です。

### 比較テスト

```powershell
dotnet run --project LiveMusicCutter.Benchmark -c Release -- ippou test.wav --neural --strong
```

`--neural` のみでは保持優先、`--neural --strong` は残留音の抑制を強めます。旧強抑制は `--strong` のみです。`processed.wav` が配信用候補、`removed.wav` が除去された音です。出力は `artifacts/benchmark` に毎回上書きされます。ログの `neural`／`neural-strong` は分離モデル使用、`candidate-only` は弱い候補のため入力を変更しなかったことを示します。連続検出を確認するまで低信頼の候補を変更しないので、曲の冒頭が残ることがあります。

正解音声が既知のモノラル合成テストは以下です。参照曲に帯域加工を施して疑似効果音を混ぜます。モノラルの同期判定許容誤差は30ms、通常のステレオテストは2サンプルです。

```powershell
dotnet run --project LiveMusicCutter.Benchmark -c Release -- ippou --mono --strong
dotnet run --project LiveMusicCutter.Benchmark -c Release -- ippou --mono --neural --strong
```

生音声コンソールにも `--neural` と `--strong` を追加しましたが、OBSネイティブブリッジの設定は従来通りで新モードの選択には未対応です。まずBenchmarkで検証してください。

検証範囲: Python/PyTorchで同等の小型ネットワークを1曲の参照音源から学習し、既知の曲位置を使用して実機録音と合成テストを比較しました。元の録音の先頭5秒を保持信号として扱い、加工した参照曲と合成した3区間では、旧強抑制の正解との差の低減量は3.87〜8.88dB、新ニューラル強抑制（マスク4乗）は9.19〜12.71dBでした。ただし独立した曲による汎化試験ではありません。実機録音40秒以降の全体音量低下は約2.87dBで、旧強抑制より小さく、歌声の完全除去や効果音保持率は未確認です。C#側のビルド・学習・推論時間・OBS実行は未検証です。実際の8曲を使った学習結果は異なります。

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

AI は登録曲から合成した正例・負例で、照合結果の誤検出を抑える小型ニューラルネットワーク（3 → 16 → 1）を学習します。音源分離ネットワークではありません。楽曲追加時は Learn で再生成してください。合成データであり、実機音質での精度は未確認です。

## 2. Benchmark（先に実行すること）

```powershell
dotnet run --project LiveMusicCutter.Benchmark -c Release -- sample test.wav --neural --strong
```

処理結果は `artifacts/benchmark/processed.wav` に保存されます。

## 3. OBSへの導入

OBSを終了し、`Build-ObsPlugin.ps1` を実行します。  
ビルドからOBSへのファイル配置まで自動で行います。

OBSのインストール先が異なる場合は、スクリプト冒頭の `$ObsPath` の初期値を変更してください。

v0.3 では既存モデルの再学習は不要です。通常モードで残る場合は強抑制モードを試せます。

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

- 学習に使用する音源は、著作権および配布元の利用規約を確認したうえで使用してください。
- 本リポジトリには、第三者の楽曲やそれらを使用した学習済みモデルは含まれていません。
- 本ツールは楽曲の完全な除去を保証するものではありません。
- 著作権保護機能や権利管理システムの回避を目的としたツールではありません。
- 配信・録画を公開する際は、各コンテンツの利用規約に従ってください。
- 開発中のため、楽曲の完全な除去や長時間の安定動作は保証していません。

## ライセンス

GPL-2.0-or-later（予定）。依存ライブラリは各ライセンスに従います。
