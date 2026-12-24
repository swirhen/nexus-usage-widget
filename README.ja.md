[English](README.md) | 日本語

# Nexus Usage Widget

Fireworks Nexus の月間プラン使用率を、Codex（ChatGPT デスクトップ）の入力欄の右隣に円形ゲージで表示する Windows 常駐ウィジェットです。

## 動作

- タスクバーの **NexusUsageWidget** アプリボタンには、月間使用率の円形グラフをリアルタイムに描画します。ダークプラムの円にミントの進捗リングと整数％を表示し、使用率が変わるとリングと数字も更新されます。タスクトレイの **Nexus Usage** アイコンは静的アイコンです。
- タスクバーのアプリボタンを左クリックしても、円形ウィジェットの表示は切り替わりません。クリックでタスクバーボタンがアクティブ化された場合は、Codex へフォーカスを戻します。
- タスクバーのアプリボタンにカーソルを合わせると、アイコンの上側に詳細カードを表示します。
- ホバー判定は全モニターのタスクバーに対応し、カーソルがあるボタンと同じモニター上に詳細カードを表示します。
- 詳細カードは対象モニターの DPI に合わせ、168 DPI では 546×525、120 DPI では 390×375 の物理ピクセルで表示します。
- Windows 標準のタスクバープレビューは、DWM のアイコニックサムネイル処理に加え、Explorer がプレビュー用の XAML／Composition ウィンドウを表示した瞬間に非表示にして、詳細カードと重ならないようにします。再表示も周期的に抑止し、ホバー終了時やマウス押下時にもう一度非表示にします。この処理はカーソルが Nexus ボタン上にあり、マウスボタンが押されていないときだけ動作します。
- トレイアイコンを左クリックすると、円形ウィジェットを開く／閉じるを切り替えます。
- トレイアイコンを右クリックすると、「表示する／非表示にする」「更新」「終了」のメニューを表示します。「終了」は常駐プロセス自体を終了します。
- ウィジェットは Codex アプリが最前面のときだけ表示されます。別のアプリに切り替えると自動で隠れ、Codex に戻ると再表示されます。
- 入力欄は Windows UI Automation で Codex の `ProseMirror` 編集領域を検出し、その右隣に配置します。ウィンドウの移動やサイズ変更にも追従します。
- 円形ゲージは月間プランの使用率を表示します。数値の下には「月間」という文字ではなく Fireworks のロゴマークを表示します。85% 以上でオレンジ、100% でホットピンクになります。
- 円形ウィジェットを左クリックすると、詳細カードの表示／非表示を切り替えます。
- 円形ウィジェットを右クリックすると、即座に使用量を再取得します。
- 詳細カードには、月間プランの使用率、状態バッジ、棒グラフ、残り、リセット日時、集計期間、取得時刻を表示します。円形ウィジェットの上に右揃えで表示します。
- 使用量は 15 秒ごとに再取得し、円形ウィジェット、詳細カード、タスクバーアイコンを更新します。トレイアイコンは静的アイコンのままです。
- ホバーすると、残り使用率、リセット日時、取得時刻を表示します。
- ウィジェットは `WS_EX_NOACTIVATE` の最前面ツールウィンドウです。クリックしても Codex のフォーカスを奪いません。
- 詳細カードも `WS_EX_NOACTIVATE` の最前面ツールウィンドウで、Codex が非アクティブになると円形ウィジェットと一緒に隠れます。

## 取得元と認証

- `GET https://api.fireworks.ai/v1/accounts/{account}/users/{user}/nexusPlanUsage`
- API キーは Nexus CLI が保存した Windows 資格情報マネージャーの `fireworks-api-key.FireworksAI` を読みます。キーはアプリ内に保存しません。
- アカウントとユーザーは `~/.nexus/minted-key.json` の `userName` から読みます。読めない場合は環境変数 `NEXUS_USER_RESOURCE` に `accounts/<account>/users/<user>` 形式で指定します。
- 現在は月間枠だけを表示します。5時間枠と週間枠は表示しません。

## 配色とロゴ

`https://nexus.fireworks.ai/` のダークモード画面から採取した配色に合わせています。

- ページ背景（ダークワイン）：`#25111A`
- 使用量カード・円形ウィジェット：`#421D2F`
- 選択項目・バッジ背景：`#5E1D45`
- リング・バーのトラック：`#592740`
- 通常のリング・バー（ミント）：`#43CF9D`
- 主文字：`#F9F7F5`
- 副文字：`#C9C2C2`
- バッジ文字：`#FFC0E7`
- 警告：`#FFBA50`
- 上限到達：`#FB2D74`

Fireworks のロゴは次の公式素材を使っています。

- ベクターロゴ：`https://nexus.fireworks.ai/images/fireworks-logos/icon.svg`

円形ウィジェットの使用率の下と、詳細カードのヘッダーにこのロゴマークを使っています。トレイアイコンはこのロゴマークを使った静的アイコンで、タスクバーアイコンのリングと％はアプリが描画します。

## 実行ファイル

`dist\NexusUsageWidget.exe`

ログイン時に自動起動するショートカットを次の場所に作成済みです。

`%APPDATA%\Microsoft\Windows\Start Menu\Programs\Startup\Nexus Usage Widget.lnk`

## 起動と終了

```powershell
# 常駐開始（タスクトレイに追加。ウィジェットは閉じた状態）
.\dist\NexusUsageWidget.exe

# テスト用に開いた状態で開始
.\dist\NexusUsageWidget.exe --open
```

終了するときは、トレイアイコンの右クリックメニューから「終了」を選びます。

## インストーラー

Inno Setup 6 でインストーラーをビルドします。

```powershell
dotnet publish -c Release -r win-x64 --self-contained false `
  -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false `
  -o dist

& "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" .\installer\NexusUsageWidget.iss
```

出力先は `installer\Output\NexusUsageWidget-Setup-<version>.exe` です。

インストーラーは次の処理を行います。

- `%LOCALAPPDATA%\Programs\Nexus Usage Widget` へユーザー単位でインストール
- スタートメニューにショートカットを作成
- 任意でデスクトップにショートカットを作成
- 任意でサインイン時の自動起動を登録
- インストール完了後にアプリを起動し、実行中タスクバーボタンとトレイアイコンを登録
- Windows の設定にアンインストーラーを登録

Windows 11 はインストーラーからサードパーティアプリをタスクバーへピン留めする正式な方法を提供していません。そのため、アプリ起動時に実行中タスクバーボタンとトレイアイコンを自動登録します。固定のピン留めを残したい場合は、実行中のタスクバーボタンを右クリックして「タスクバーにピン留めする」を選びます。

EXE には Fireworks ロゴのアプリアイコンを埋め込んでいます。そのため、ピン留めしたタスクバーアイコンにも青い汎用アイコンではなく Fireworks ロゴが表示されます。

## ビルドと発行

```powershell
dotnet publish -c Release -r win-x64 --self-contained false `
  -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false `
  -o dist
```

.NET 9 の Windows デスクトップランタイムが必要です。

## ログ

`%LOCALAPPDATA%\NexusUsageWidget\widget.log`

取得エラーや UI Automation の例外だけを記録します。正常時は起動と終了の記録だけです。

## 注意

- 入力欄の検出は ChatGPT（Codex）デスクトップの現在の UI 構造に依存します。アプリの更新で `ProseMirror` の構造が変わった場合は調整が必要です。
- タスクバーのアイコンは Windows 11 の通知アイコン設定で表示にしています。見当たらない場合は、タスクバーの「^」を開いて **Nexus Usage** を確認してください。
- タスクバーのアプリボタンを右クリックして「ウィンドウを閉じる」を選ぶと、常駐プロセスを終了します。同じメニューの「タスクを終了する」と、トレイアイコンの右クリックメニューの「終了」もプロセスを終了します。
- 標準タスクバープレビューの抑止は Windows 11 の Explorer が使う XAML ウィンドウを対象にしています。Windows の更新で実装が変わった場合は調整が必要です。
- タスクバーにピン留めが多いと、実行中アプリのボタンが空き枠に表示されないことがあります。タスクバーに **NexusUsageWidget** のボタンが見えない場合は、ピン留めを1つ外すか、表示された **NexusUsageWidget** をタスクバーにピン留めしてください。
