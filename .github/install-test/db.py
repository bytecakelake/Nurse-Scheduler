#!/usr/bin/env python3
"""설치 시험에서 roster.db를 확인하거나 표시용 직원을 더한다. 앱이 꺼져 있을 때만 쓴다.

  db.py check <roster.db>      # 표, 기본 팀(1팀·2팀), 직원 0명, 무결성을 확인(어긋나면 종료 코드 1)
  db.py mark <roster.db>       # 표시용 직원 한 명을 더한다
  db.py verify-mark <roster.db>  # 표시용 직원이 그대로 있고 팀이 같은지 확인
"""
import sqlite3
import sys

TABLES = {
    "StaffMemberEntity", "WantedOffEntity", "ConfirmedScheduleEntity", "SavedRosterInfoEntity",
    "ShiftColorEntity", "AppSettingEntity", "TeamEntity",
}
TEAMS = [(1, "1팀", 0), (2, "2팀", 0)]
MARK_NAME = "설치시험 직원"


def fail(message):
    print(f"실패: {message}")
    sys.exit(1)


def open_db(path):
    return sqlite3.connect(path, timeout=10)


def check_common(con):
    names = {r[0] for r in con.execute("SELECT name FROM sqlite_master WHERE type = 'table'")}
    missing = TABLES - names
    if missing:
        fail(f"없는 표: {sorted(missing)}")
    if list(con.execute("PRAGMA integrity_check")) != [("ok",)]:
        fail("integrity_check")
    teams = list(con.execute("SELECT Id, Name, IsDeleted FROM TeamEntity ORDER BY Id"))
    if teams != TEAMS:
        fail(f"팀 기대 {TEAMS} / 실제 {teams}")
    print(f"표 {len(TABLES)}개와 팀 {teams} 확인")


def main(argv):
    if len(argv) != 3:
        print(__doc__)
        sys.exit(2)
    command, path = argv[1], argv[2]
    con = open_db(path)
    if command == "check":
        check_common(con)
        staff = con.execute("SELECT COUNT(*) FROM StaffMemberEntity").fetchone()[0]
        if staff != 0:
            fail(f"새로 설치한 DB의 직원 수 기대 0 / 실제 {staff}")
        print("직원 0명 확인")
    elif command == "mark":
        con.execute("INSERT INTO StaffMemberEntity (Name, Role, TeamId, MaxConsecutiveDays) VALUES (?, 2, 1, 4)", (MARK_NAME,))
        con.commit()
        print(f"표시용 직원 추가: 직원 {con.execute('SELECT COUNT(*) FROM StaffMemberEntity').fetchone()[0]}명")
    elif command == "verify-mark":
        check_common(con)
        rows = list(con.execute("SELECT Name, Role, TeamId, MaxConsecutiveDays FROM StaffMemberEntity"))
        if rows != [(MARK_NAME, 2, 1, 4)]:
            fail(f"직원 기대 [{MARK_NAME}] / 실제 {rows}")
        print("표시용 직원 보존 확인")
    else:
        print(__doc__)
        sys.exit(2)
    con.close()


if __name__ == "__main__":
    main(sys.argv)
