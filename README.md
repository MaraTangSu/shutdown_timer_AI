# 잘가요 타이머

지정한 시각에 Windows PC를 종료하는 작은 프로그램입니다.

## 다운로드
[Releases](https://github.com/MaraTangSu/shutdown_timer_AI/releases/latest)에서 zip을 받아 압축을 풀고 `ShutdownTimer.exe`를 실행하세요. 설치는 필요 없습니다.

## 기능
- 시·분 숫자를 위/아래로 드래그하거나 휠을 굴려 종료 시각 지정 (분은 10분 단위)
- [6시에 퇴근] 버튼으로 18:00 종료 예약
- 예약 변경과 취소, 현재 예약 상태 표시
- 종료 10초 전 알림 (프로그램을 꺼도 예약과 알림은 유지)
- 배경 이미지 변경: 창 맨 오른쪽 아래 구석을 클릭하거나 Ctrl+V로 붙여넣기 (PNG, JPG, BMP, GIF, WEBP)

## 빌드
`build.bat`을 실행하면 `ShutdownTimer.exe`가 만들어집니다. Windows에 들어 있는 .NET Framework 4.x 컴파일러를 쓰므로 따로 설치할 것은 없습니다.

## 참고
- 예약 시각이 되면 열려 있는 프로그램이 강제로 닫힙니다. 작업 중인 파일은 미리 저장하세요.
- WEBP 배경은 Windows의 "WebP 이미지 확장"이 있어야 쓸 수 있습니다.
- 예약 정보와 배경은 `%LOCALAPPDATA%\ShutdownTimer`에 저장됩니다.
