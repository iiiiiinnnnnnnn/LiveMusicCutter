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

登録した楽曲を生配信の混合音声から選択的に除去するための Windows x64 向け実験プロジェクトです。
C# / .NET 9 を本体とし、OBS のネイティブフィルターに必要な接続部分のみ C++ を使います。
Python、WPF は使用しません。

**状態: v0.6 高頻度検索・設定ファイルに対応した実験用ソース。作成環境に .NET SDK・Windows・OBS SDK がないため、ビルド、実機、OBS での動作は未確認です。配信用の完成品・保証付きの除去フィルターではありません。**

## 構成

| プロジェクト | 役割 |
| --- | --- |
| LiveMusicCutter.Core | 音源読み込み、参照モデル保存、FFT 相互相関、同期、波形減算、TorchSharp の照合判定 |
| LiveMusicCutter.Learn | コンソール学習ツール |
| LiveMusicCutter.Benchmark | コンソールの検出・同期・速度・除去精度評価 |
| LiveMusicCutter.Plugin | コンソールの生音声テスト、OBS ネイティブ接続用 .NET エントリポイント |
| LiveMusicCutter.Plugin/Native | CMake でビルドする OBS C++ フィルター |
| Music | 登録する WAV、MP3、Ogg Vorbis |
| Models | 学習済みモデル |

全 C# プロジェクトは `LiveMusicCutter.sln` に含まれています。ネイティブ接続部は Plugin 配下の別 CMake ビルドです。

## 必要環境

- Windows 11 x64、.NET 9 SDK（Visual Studio 2022 17.12 以降等の .NET 9 対応 IDE、または CLI）
- NuGet の復元ができるネット接続。TorchSharp-cpu / LibTorch は容量が大きいため初回取得に注意。
- Windows x64 用 Visual C++ ランタイム（必要な場合）
- OBS 本体は Benchmark / Learn には不要。学習は初版では CPU のみ。

```powershell
dotnet restore LiveMusicCutter.sln
dotnet build LiveMusicCutter.sln -c Release
```

## 1. Learn

1. `Music` フォルダー直下へ WAV / MP3 / OGG (Vorbis) を入れる。2 秒以上、モノラルまたはステレオのみ。Ogg Opus は非対応。
2. Learn をスタートアッププロジェクトにして起動するか、以下を実行。
3. 全曲の一覧が表示されるので、モデル名を入力する。全曲を登録し、既存モデルへの上書きはしない。

```powershell
dotnet run --project LiveMusicCutter.Learn -c Release
```

例えば `Railgun2` と入力した場合:

```text
Models/
└── Railgun2/
    ├── reference.lmc
    └── model_weights.dat
```

- `reference.lmc`: 本プロジェクト独自のバージョン付きバイナリ参照データ。48 kHz ステレオ float の波形と曲名を格納。音響指紋だけでは波形の減算ができないため、参照波形が必要。ファイルには楽曲そのものが含まれます。
- `model_weights.dat`: TorchSharp の `Module.save()` で保存した学習済み重み。拡張子はライブラリの例に合わせたもの。単体では利用不可で、同じ構造の Core と reference.lmc が必要。

AI は登録曲から合成した正例・負例で、照合結果の誤検出を抑える小型ニューラルネットワーク（3 → 16 → 1）を学習します。音源分離ネットワークではありません。楽曲追加時は Learn で再生成してください。合成データであり、実機音質での精度は未確認です。

## 2. Benchmark（先に実行すること）

```powershell
dotnet run --project LiveMusicCutter.Benchmark -c Release -- Railgun2
```

登録曲から5秒以下の区間を抽出し、疑似効果音を混ぜ、曲名・サンプル位置・処理時間・ターゲットとの差の低減量を表示。未登録音の誤除去も表示します。`artifacts/benchmark` に混合音、正解音、処理音を出力します。独立した実測データでの検証ではなく、合成信号によるスモークテストです。

実機で録音した音で試す場合（正解音源がないので、除去精度の数値評価はせず、音を聞いて比較）:

```powershell
dotnet run --project LiveMusicCutter.Benchmark -c Release -- Railgun2 'C:\Audio\capture.wav'
```

`--no-ai` は従来の波形方式の AI 判定のみを無効にします。

v0.3 では既存モデルの再学習は不要です。通常モードで残る場合は強抑制モードを試せます。

```powershell
dotnet run --project LiveMusicCutter.Benchmark -c Release -- ippou test.wav
dotnet run --project LiveMusicCutter.Benchmark -c Release -- ippou test.wav --strong
```

`artifacts/benchmark/processed.wav` が処理結果、`removed.wav` は元の音声から引いた成分です。実行のたびに上書きします。ログの `adaptive-mask` は通常抑制、`adaptive-strong` は強抑制、`adaptive` は波形・位相補正による減算のみです。

- 0.5秒ずつの相互相関で、特徴量による粗い位置を±30msの範囲でサンプル単位に補正。
- 複素伝達関数の減算後に、参照楽曲の周波数パワーと残留信号から推定したマスクで抑制。
- 強い初回一致または連続した曲・位置の一致があり、波形予測も検証を通過した場合だけ残留抑制を適用。強抑制は声・効果音を巻き込む可能性が高くなります。
- OBS側は通常モードを利用します。強抑制は現段階ではBenchmarkのオプションのみ。
- 提供された実機音声と1曲の参照音源について、既知の一致位置（40秒以降）を利用した別実装による試験では音声全体の減衰が増加。BGM単独の正解信号がないため、楽曲除去精度・効果音保持率は不明。C#版のビルド、全8曲からの検出、実時間処理速度は未検証。


### v0.3: 実機モノラル対応・残留BGM抑制

- 左右がほぼ同じ入力では、24 kHz モノラルの14帯域の対数エネルギーの時間変化を利用して曲と位置を検出します。検出後は次の位置の近傍を先に検索します。
- 8192サンプルのSTFTを用い、参照音源の左右から複素伝達関数を推定し、異なる時間区間で予測できる成分だけを減算します。この方式では従来のTorchSharp分類器は使用しません。
- ステレオ入力には従来の波形方式を維持。実機がステレオの場合の適応除去は未対応です。
- 既存の `reference.lmc` と `model_weights.dat` はそのまま使用できます。再学習は不要です。起動時に帯域特徴量のインデックスを作成するので、初期化時間・メモリは増えます。
- `method=adaptive` の `offset` は10ms単位の概算位置です。`removed` は処理対象フレーム数で、除去成功率ではありません。従来の合成テストの厳密なサンプル同期判定とは意味が異なります。

検証: 提供された実機WAV (78.123秒) と only my railgun の1曲を用いた同等アルゴリズムの Python 数値検証では、40秒から末尾までの8区間で自動検出・補正できました。音声全体のパワー低減は各区間約0.37～2.38 dBで、BGM単独の低減量ではありません。完全除去は未達、効果音の保持も正解音声がないため定量評価できません。8曲を登録した状態での競合検出、C#ビルド、RTF、OBS動作は未検証です。Pythonは今回の検証にだけ使用しており、このソリューションの実行には不要です。


RTF は処理秒数 / 音声秒数です。1 未満が継続配信の必要条件で、余裕を持たせるには 0.6 以下を目標にしてください。初回は FFT の参照スペクトル作成時間を別計測します。

## 3. 生音声テスト（OBS のネイティブ DLL が不要な経路）

VB-CABLE 等を別途インストールし、録音デバイスと再生デバイスを選択します。

```powershell
dotnet run --project LiveMusicCutter.Plugin -c Release
# 例: モデル Railgun2、入力番号 1、出力番号 3、15 秒遅延
dotnet run --project LiveMusicCutter.Plugin -c Release -- Railgun2 1 3 15
```

出力デバイスは仮想ケーブルの再生側を選択し、OBS でその録音側をキャプチャしてください。直接の実機音声と二重にならないようにします。コンソールに処理状況と期限切れ・ドロップ数を表示。デバイス間の長時間クロックずれは未対策です。

## 4. OBS ネイティブフィルター（実験用）

Windows x64 の OBS に対応した libobs の開発用 CMake パッケージ、Visual C++ ビルドツール、CMake 3.24 以上、インストール済みの .NET 9 x64 ランタイムが必要です。OBS 本体をインストールしただけでは libobs 開発環境は揃いません。

まず Plugin を framework-dependent として publish します。

```powershell
dotnet publish LiveMusicCutter.Plugin -c Release -r win-x64 --self-contained false -o artifacts/managed
```

.NET SDK の `packs/Microsoft.NETCore.App.Host.win-x64/<version>/runtimes/win-x64/native` にある `nethost.h`、`hostfxr.h`、`coreclr_delegates.h`、`libnethost.lib` を使用します。以下の2つのパスは自分の環境に変更します。

```powershell
cmake -S LiveMusicCutter.Plugin/Native -B artifacts/native -A x64 `
  -DCMAKE_PREFIX_PATH='C:/path/to/libobs-sdk' `
  -DDOTNET_NATIVE_DIR='C:/Program Files/dotnet/packs/Microsoft.NETCore.App.Host.win-x64/9.0.0/runtimes/win-x64/native'
cmake --build artifacts/native --config Release
cmake --install artifacts/native --config Release --prefix artifacts/obs-package
New-Item -ItemType Directory -Force artifacts/obs-package/data/obs-plugins/live-music-cutter/managed
Copy-Item artifacts/managed/* artifacts/obs-package/data/obs-plugins/live-music-cutter/managed -Recurse -Force
```

OBS を終了してから `artifacts/obs-package` 内の `obs-plugins` と `data` を OBS のインストールディレクトリにマージします（管理者権限が必要な場合あり）。DLL と .NET publish の全ファイルが必要です。

OBS を再起動し、音声ソースのフィルターに `Live Music Cutter (Experimental)` を追加。モデルのフォルダーを指定し、音声遅延と AI 照合の有効/無効を設定します。設定変更時はバッファがリセットされます。未設定・モデル読み込み失敗・非対応形式ではフィルターが音声をミュートします。OBS ログを確認してください。

OBS のサンプルレートは 48 kHz、チャンネルはステレオに固定してください。音声のみを 15 秒遅延するので、映像とマイクも同じ遅延に合わせてください。映像の種類に対応する OBS の映像遅延フィルター等を使用します。マイクは利用可能な別の音声遅延フィルター等で調整が必要です。標準の配信遅延を設定するだけでは同期しません。ソースごとの実測による補正が必要です。OBS の設定で許容される映像遅延以上を選ぶ場合は、映像側に別途バッファが必要です。

## 処理方式・初版の制約

- 5 秒単位で入力を取得、4 kHz の相互相関を FFT で全登録曲に対して探索、48 kHz で位置を再探索。左右それぞれのゲインを最小二乗推定し、登録曲波形を減算。
- 1ブロック1曲、2秒以上の一致を前提。短いジングル、曲切り替え、ループ境界、テンポ変更、強いEQ、圧縮、左右の混合、長時間のクロックずれに未対応。曲数・曲長に比例して CPU・RAM 使用量が増えます。
- 既知楽曲の一致が取れない場合は入力音声がそのまま出力されます。配信中に楽曲が一切流れないことを保証する仕組みではありません。
- 音声コールバックでは FFT / AI を実行せず、別スレッドで処理。15 秒（設定可能10〜60秒、5秒刻み）で固定遅延。起動直後と処理が間に合わないブロックは無音。v0.5は8秒取得後に最初の1秒を確定するため、15秒設定では約7秒の猶予があり、平均 RTF < 1 が必要です。
- リアルタイムスレッドには現段階でバッファ割り当て・短いロックが残っています。将来的にプールやロックフリー化を検討してください。
- 生配信では使用前に録音テスト・負荷テスト・権利確認をしてください。楽曲除去は権利許諾の代わりにはなりません。登録した楽曲・モデルを GitHub に公開しないでください。

## 参考

- [TorchSharp](https://github.com/dotnet/TorchSharp)
- [TorchSharp model save/load](https://github.com/dotnet/TorchSharp/wiki/Sharing-Model-Data-between-PyTorch-and-TorchSharp)
- [NAudio](https://github.com/naudio/NAudio)
- [NVorbis](https://github.com/NVorbis/NVorbis)
- [MathNet.Numerics](https://numerics.mathdotnet.com/)
- [OBS Plugin API](https://docs.obsproject.com/plugins)
- [.NET native hosting](https://learn.microsoft.com/dotnet/core/tutorials/netcore-hosting)

ライセンス: GPL-2.0-or-later（OBS とリンクする部分の互換性を考慮した暫定選択）。第三者依存ライブラリのライセンスはそれぞれの規約に従ってください。
