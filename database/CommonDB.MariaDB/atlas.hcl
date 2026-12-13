# Atlas: 테이블 변경 스크립트(migrations/) 생성 전용. 실행은 DbUp(Runner)이 한다.
#   schema/       원하는 최종 테이블 정의 — 프로시저·함수는 넣지 않는다
#   migrations/   atlas migrate diff 가 만든 변경 스크립트 + atlas.sum
#
#   ATLAS_DEV_URL : 비교용으로 매번 비우고 쓰는 빈 개발 DB(스키마) (실제 데이터 DB 를 넣지 말 것)
#     예) maria://root:pass@localhost:3307/atlas_dev
#     Docker 가 있으면 "docker://mariadb/11.4/dev" 도 된다.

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
