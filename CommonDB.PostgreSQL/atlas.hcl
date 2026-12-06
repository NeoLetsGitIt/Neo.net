# Atlas: 테이블 변경 스크립트(migrations/) 생성 전용. 실행은 DbUp(Runner)이 한다.
#   schema/       원하는 최종 테이블 정의 (CREATE TABLE / INDEX / COMMENT) — 함수·프로시저는 넣지 않는다
#   migrations/   atlas migrate diff 가 만든 변경 스크립트 + atlas.sum
#
#   ATLAS_DEV_URL : 비교용으로 매번 비우고 쓰는 빈 개발 DB (실제 데이터 DB 를 넣지 말 것)
#     예) postgres://postgres:pass@localhost:5432/atlas_dev?sslmode=disable&search_path=public
#     search_path=public 을 붙여야 스키마 이름 없이 비교된다.
#     Docker 가 있으면 "docker://postgres/17/dev?search_path=public" 도 된다.

variable "dev_url" {
  type    = string
  default = getenv("ATLAS_DEV_URL")
}

env "dev" {
  src = "file://schema"
  dev = var.dev_url

  migration {
    dir = "file://migrations"
  }

  format {
    migrate {
      diff = "{{ sql . \"  \" }}"
    }
  }
}
