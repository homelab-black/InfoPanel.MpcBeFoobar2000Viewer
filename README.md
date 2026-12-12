# InfoPanel.MpcBeFoobar2000Viewer
InfoPanelのプラグインで、MPC-BE、foobar2000に特化して再生状況や歌詞を表示させるものです。
詳細、使い方は別途Zennの記事で紹介する予定です。

## MPC-BE について
以下のリポジトリのREADME.mdを参照して、HTTPの機能を有効にしてください。

https://github.com/homelab-black/turzx-mpcbe-monitor

機能自体はほぼ同じです。


## foobar2000 について
Beefweb Remote Control のコンポーネント追加し、HTTP接続できるように設定してください。

また、OpenLyricsのコンポーネントを追加し、Local fileesの以下の項目の設定をすると本プラグインの価値が飛躍的向上すると思います。
- file name format : Lyrics\%filename%
- Storage directory : Same directory as the track
