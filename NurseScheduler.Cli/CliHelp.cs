namespace NurseScheduler.Cli;

/// <summary>도움말. 모든 문구는 한국어다.</summary>
internal static class CliHelp
{
    public static void Show(Terminal term, string? command)
    {
        switch (command)
        {
            case "generate":
                term.Line("""
                    사용법: nurse-scheduler generate <연-월> [옵션]

                    그 달의 근무표를 만들어 바로 저장합니다. 앱의 '생성하기'와 같은 규칙과 같은 만들기 설정을 씁니다.
                    규칙을 지키는 근무표가 없으면 저장하지 않고 이유를 알립니다(휴무 기준만 --relax나 앱 설정으로 완화할 수 있고, 다른 규칙은 완화하지 않습니다).
                    이미 저장된 달이면 계산하기 전에 바꿀지 묻습니다. 터미널이 아닌 입력에서는 묻지 않고 거절하므로 --replace가 필요합니다.
                    계산 중 Ctrl+C를 한 번 누르면 멈춥니다. 그때까지 찾은 근무표가 있으면 저장할지 묻고, 없거나 대답하지 않으면
                    아무것도 바꾸지 않습니다. 한 번 더 누르면 바로 끝냅니다.

                    옵션:
                      --fairness <fast|normal|thorough>  이번만 쓸 공정성 단계(기본은 앱 설정). 빠르게, 보통, 꼼꼼하게
                      --seed <정수>                      이번만 쓸 시드. 워커를 1로 둔 설정과 함께 쓰면 같은 근무표를 다시 만듭니다
                      --exclude-night <직원,...>         추가 밤 근무자에서 뺄 직원(이름이나 번호, 쉼표로 구분). 기본은 리더가 아닌 모든 직원
                      --relax                            이번만 휴무 기준(토·일 + 1일) 완화를 허락합니다. 휴무가 모자란 달에만 쓰며 쓴 내용을 알립니다(설정이 자동이면 이미 허락)
                      --replace                          저장된 근무표가 있어도 묻지 않고 바꿉니다
                    """);
                break;
            case "check":
                term.Line("""
                    사용법: nurse-scheduler check <연-월>

                    저장된 그 달 근무표를 하드 규칙과 확인할 내용으로 검사합니다. 아무것도 바꾸지 않습니다.
                    규칙 위반이 있으면 종료 코드 1, 없으면 0입니다.
                    """);
                break;
            case "export":
                term.Line("""
                    사용법: nurse-scheduler export <연-월> [파일] [--replace]

                    저장된 그 달 근무표를 엑셀(.xlsx) 파일로 내보냅니다. 파일을 주지 않으면 현재 폴더에 '근무표_연-월.xlsx'로 씁니다.
                    같은 이름의 파일이 있으면 덮어쓸지 묻습니다. 터미널이 아닌 입력에서는 묻지 않고 쓰지 않으므로 --replace가 필요합니다.
                    """);
                break;
            case "import":
                term.Line("""
                    사용법: nurse-scheduler import <연-월> <파일> [--replace]

                    엑셀(.xlsx) 파일을 읽어 그 달의 근무표로 바로 저장합니다(앱의 '불러오기'와 같습니다).
                    직원은 이름과 ID로 맞추고 직원 정보는 바꾸지 않습니다. 건너뛴 행은 알려 줍니다.
                    이미 저장된 달이면 바꿀지 묻습니다. 터미널이 아닌 입력에서는 묻지 않고 거절하므로 --replace가 필요합니다.
                    """);
                break;
            case "staff":
                term.Line("""
                    사용법: nurse-scheduler staff [연-월]

                    직원 목록(번호, 이름, 팀, 역할, 상태)을 보입니다. 연-월을 주면 그 달에 일하는 직원만 보입니다.
                    직원 등록·수정·퇴사는 앱에서 합니다.
                    """);
                break;
            default:
                term.Line("""
                    nurse-scheduler: 간호사 근무표 명령줄 도구 (NurseScheduler 앱과 같은 데이터를 씁니다)

                    사용법: nurse-scheduler <명령> [인자] [옵션]

                    명령:
                      generate <연-월>          근무표를 만들어 저장합니다
                      check <연-월>             저장된 근무표를 규칙에 맞는지 검사합니다
                      export <연-월> [파일]     저장된 근무표를 엑셀 파일로 내보냅니다
                      import <연-월> <파일>     엑셀 파일을 읽어 그 달의 근무표로 저장합니다
                      staff [연-월]             직원 목록을 보입니다
                      version                   버전을 보입니다
                      help [명령]               도움말을 보입니다(`<명령> --help`도 됩니다)

                    연-월은 2027-01처럼 씁니다. 만든 근무표와 불러온 근무표는 확인 없이 바로 저장되지만,
                    이미 저장된 달을 바꿀 때와 이미 있는 파일을 덮어쓸 때는 먼저 묻습니다.

                    종료 코드: 0 성공, 1 실패(만들 수 없음, 규칙 위반, 저장·파일 오류), 2 사용법 오류, 3 하지 않음(아니오, 취소, 물을 수 없어 거절)
                    """);
                break;
        }
    }
}
