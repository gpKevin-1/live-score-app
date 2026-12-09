<script setup>
import { ref, computed, onMounted, watch, nextTick } from 'vue'
import * as signalR from '@microsoft/signalr'

const hubUrl = import.meta.env.VITE_HUB_URL || "http://localhost:5190/scoreHub"
const apiBaseUrl = hubUrl.replace(/\/scoreHub\/?$/i, "")

const STORAGE_CLEARED_KEY = 'manager_groups_cleared_v1'
const STORAGE_COURT_COUNT_KEY = 'manager_court_count_v1'

const createEmptyCourt = (index) => ({
          courtId: `court_${index}`,
          name: `第 ${index} 場地 (Court ${index})`,
          matchId: index < 10 ? `match_0${index}` : `match_${index}`,
          eventCategory: '男子單打',
          round: '預賽 / 小組賽',
          assignedAdmin: '尚未指派',
          teamA: '',
          teamB: '',
          scoreA: 0,
          scoreB: 0,
          setA: 0,
          setB: 0,
          currentSet: 1,
          server: 'A',
          status: '準備中',
          elapsedSeconds: 0,
          isSaved: false,
          isReadyForReferee: false
})

const getDefaultCourts = (count = 3) => {
          const presets = [
            {
              courtId: 'court_1',
              name: '第 1 場地 (Court 1)',
              matchId: 'match_01',
              eventCategory: '男子雙打',
              round: '預賽 / 小組賽',
              assignedAdmin: '尚未指派',
              teamA: '林志傑 / 曾文鼎',
              teamB: '野獸隊',
              scoreA: 0,
              scoreB: 0,
              setA: 0,
              setB: 0,
              currentSet: 1,
              server: 'A',
              status: '準備中',
              elapsedSeconds: 0,
              isSaved: false,
              isReadyForReferee: false
            },
            {
              courtId: 'court_2',
              name: '第 2 場地 (Court 2)',
              matchId: 'match_02',
              eventCategory: '女子單打',
              round: '預賽 / 小組賽',
              assignedAdmin: '尚未指派',
              teamA: '戴資穎',
              teamB: '山口茜',
              scoreA: 0,
              scoreB: 0,
              setA: 0,
              setB: 0,
              currentSet: 1,
              server: 'A',
              status: '準備中',
              elapsedSeconds: 0,
              isSaved: false,
              isReadyForReferee: false
            },
            {
              courtId: 'court_3',
              name: '第 3 場地 (Court 3)',
              matchId: 'match_03',
              eventCategory: '男子單打',
              round: '預賽 / 小組賽',
              assignedAdmin: '尚未指派',
              teamA: '周天成',
              teamB: '安賽龍',
              scoreA: 0,
              scoreB: 0,
              setA: 0,
              setB: 0,
              currentSet: 1,
              server: 'A',
              status: '準備中',
              elapsedSeconds: 0,
              isSaved: false,
              isReadyForReferee: false
            }
          ]

          const result = []
          for (let i = 1; i <= count; i++) {
            if (presets[i - 1]) {
              result.push({ ...presets[i - 1] })
            } else {
              result.push(createEmptyCourt(i))
            }
          }
          return result
}

const getDefaultWaitingMatches = () => ([
          { id: 'match_04', eventCategory: '男子雙打', round: '準決賽', teamA: '李洋 / 王齊麟', teamB: '梁偉鏗 / 王昶' },
          { id: 'match_05', eventCategory: '男子單打', round: '決賽', teamA: '王子維', teamB: '駱建佑' }
])

const savedCount = Number(localStorage.getItem(STORAGE_COURT_COUNT_KEY))
const courtCount = ref(savedCount >= 1 && savedCount <= 8 ? savedCount : 3)
const isClearedBefore = ref(localStorage.getItem(STORAGE_CLEARED_KEY) === 'true')

const courts = ref(
          isClearedBefore.value
            ? getDefaultCourts(courtCount.value).map(c => ({ ...c, teamA: '', teamB: '', assignedAdmin: '尚未指派' }))
            : getDefaultCourts(courtCount.value)
)

// 自訂連結網域（若需要改成區網 IP 或正式網域可自行調整，預設自動抓目前 origin）
const customBaseOrigin = ref(typeof window !== 'undefined' ? window.location.origin : 'http://localhost:5173')
const boardQrCanvas = ref(null)
const adminQrCanvas = ref(null)
const copiedTarget = ref('')

const boardUrl = computed(() => {
          const cleanOrigin = (customBaseOrigin.value || '').trim().replace(/\/+$/, '')
          return `${cleanOrigin}/board?courts=${courtCount.value}`
})

const adminUrl = computed(() => {
          const cleanOrigin = (customBaseOrigin.value || '').trim().replace(/\/+$/, '')
          return `${cleanOrigin}/admin?courts=${courtCount.value}`
})

// 輕量純 JS QR Code 矩陣產生器（支援 Byte 模式、版本 1~10，免外部套件）
const buildQrMatrix = (text) => {
          const bytes = new TextEncoder().encode(text)
          const bitLen = bytes.length * 8

          const capacities = [
            { version: 1, size: 21, dataBytes: 19 },
            { version: 2, size: 25, dataBytes: 34 },
            { version: 3, size: 29, dataBytes: 55 },
            { version: 4, size: 33, dataBytes: 80 },
            { version: 5, size: 37, dataBytes: 108 },
            { version: 6, size: 41, dataBytes: 136 },
            { version: 7, size: 45, dataBytes: 156 },
            { version: 8, size: 49, dataBytes: 194 },
            { version: 9, size: 53, dataBytes: 232 },
            { version: 10, size: 57, dataBytes: 274 }
          ]

          const spec = capacities.find(c => bytes.length + 3 <= c.dataBytes) || capacities[capacities.length - 1]
          const size = spec.size
          const matrix = Array.from({ length: size }, () => Array(size).fill(null))
          const reserved = Array.from({ length: size }, () => Array(size).fill(false))

          const placeFinder = (row, col) => {
            for (let r = -1; r <= 7; r++) {
              for (let c = -1; c <= 7; c++) {
                const rr = row + r
                const cc = col + c
                if (rr < 0 || rr >= size || cc < 0 || cc >= size) continue
                const isBorder = r === -1 || r === 7 || c === -1 || c === 7
                const isOuter = r === 0 || r === 6 || c === 0 || c === 6
                const isCenter = r >= 2 && r <= 4 && c >= 2 && c <= 4
                matrix[rr][cc] = !isBorder && (isOuter || isCenter)
                reserved[rr][cc] = true
              }
            }
          }

          placeFinder(0, 0)
          placeFinder(0, size - 7)
          placeFinder(size - 7, 0)

          for (let i = 8; i < size - 8; i++) {
            const val = i % 2 === 0
            if (!reserved[6][i]) {
              matrix[6][i] = val
              reserved[6][i] = true
            }
            if (!reserved[i][6]) {
              matrix[i][6] = val
              reserved[i][6] = true
            }
          }

          if (size - 8 >= 0) {
            matrix[size - 8][8] = true
            reserved[size - 8][8] = true
          }

          for (let i = 0; i < 9; i++) {
            if (i < size) {
              reserved[8][i] = true
              reserved[i][8] = true
            }
            if (size - 1 - i >= 0) {
              reserved[8][size - 1 - i] = true
              reserved[size - 1 - i][8] = true
            }
          }

          const bits = [0, 1, 0, 0]
          const lenVal = Math.min(bytes.length, 255)
          for (let b = 7; b >= 0; b--) bits.push((lenVal >> b) & 1)
          for (let i = 0; i < bytes.length; i++) {
            for (let b = 7; b >= 0; b--) bits.push((bytes[i] >> b) & 1)
          }
          const maxBits = spec.dataBytes * 8
          while (bits.length < maxBits && bits.length < bitLen + 4 + 8 + 4) bits.push(0)
          while (bits.length % 8 !== 0 && bits.length < maxBits) bits.push(0)
          let padToggle = true
          while (bits.length < maxBits) {
            const padByte = padToggle ? 0xec : 0x11
            for (let b = 7; b >= 0 && bits.length < maxBits; b--) bits.push((padByte >> b) & 1)
            padToggle = !padToggle
          }

          let bitIdx = 0
          let dirUp = true
          for (let col = size - 1; col > 0; col -= 2) {
            if (col === 6) col = 5
            for (let step = 0; step < size; step++) {
              const row = dirUp ? size - 1 - step : step
              for (let cOffset = 0; cOffset < 2; cOffset++) {
                const c = col - cOffset
                if (!reserved[row][c]) {
                  const bit = bitIdx < bits.length ? bits[bitIdx++] === 1 : ((row + c) % 2 === 0)
                  const masked = ((row + c) % 2 === 0) ? !bit : bit
                  matrix[row][c] = masked
                }
              }
            }
            dirUp = !dirUp
          }

          return matrix
}

const renderQrToCanvas = (canvasEl, text) => {
          if (!canvasEl) return
          const ctx = canvasEl.getContext('2d')
          if (!ctx) return
          const matrix = buildQrMatrix(text)
          const count = matrix.length
          const scale = 6
          const quietZone = 4
          const totalPx = (count + quietZone * 2) * scale

          canvasEl.width = totalPx
          canvasEl.height = totalPx

          ctx.fillStyle = '#ffffff'
          ctx.fillRect(0, 0, totalPx, totalPx)

          ctx.fillStyle = '#0f172a'
          for (let r = 0; r < count; r++) {
            for (let c = 0; c < count; c++) {
              if (matrix[r][c]) {
                ctx.fillRect(
                  (c + quietZone) * scale,
                  (r + quietZone) * scale,
                  scale,
                  scale
                )
              }
            }
          }
}

const refreshQrCodes = async () => {
          await nextTick()
          renderQrToCanvas(boardQrCanvas.value, boardUrl.value)
          renderQrToCanvas(adminQrCanvas.value, adminUrl.value)
}

watch([boardUrl, adminUrl], () => {
          refreshQrCodes()
}, { immediate: true })

const copyLink = async (targetKey, urlText) => {
          try {
            await navigator.clipboard.writeText(urlText)
            copiedTarget.value = targetKey
            setTimeout(() => {
              if (copiedTarget.value === targetKey) copiedTarget.value = ''
            }, 2000)
          } catch {
            prompt('請手動複製以下連結：', urlText)
          }
}

const availableAdmins = ref([
          '裁判 A (王小明)',
          '裁判 B (李大華)',
          '裁判 C (張志豪)',
          '裁判 D (陳美玲)'
])

const availableEvents = ref([
          '男子單打',
          '女子單打',
          '男子雙打',
          '女子雙打',
          '混合雙打'
])

const newEventName = ref('')
const waitingMatches = ref(isClearedBefore.value ? [] : getDefaultWaitingMatches())
const newAdminName = ref('')

// 記錄 DB 裡目前出現過的最大賽事編號數字
const dbMaxMatchNumber = ref(0)

const newMatch = ref({
          id: 'match_01',
          eventCategory: '男子單打',
          round: '預賽 / 小組賽',
          teamA: '',
          teamB: ''
})

const matchHistory = ref([])
const searchQuery = ref('')

const formatMatchIdByNumber = (num) => {
          return num < 10 ? `match_0${num}` : `match_${num}`
}

const extractMatchNumber = (matchId) => {
          if (!matchId) return 0
          const m = String(matchId).match(/(\d+)$/)
          return m ? Number(m[1]) : 0
}

const computeNextMatchId = () => {
          let maxNum = dbMaxMatchNumber.value

          for (const w of waitingMatches.value) {
            maxNum = Math.max(maxNum, extractMatchNumber(w.id))
          }
          for (const c of courts.value) {
            maxNum = Math.max(maxNum, extractMatchNumber(c.matchId))
          }
          for (const h of matchHistory.value) {
            maxNum = Math.max(maxNum, extractMatchNumber(h.matchId))
          }

          return formatMatchIdByNumber(maxNum + 1)
}

const refreshNextMatchIdFromDb = async () => {
          try {
            const res = await fetch(`${apiBaseUrl}/api/matches/next-id`)
            if (res.ok) {
              const data = await res.json()
              dbMaxMatchNumber.value = Number(data.maxNumber) || 0
            }
          } catch (e) {
            console.warn("無法從後端取得 next-id，改以本地現有資料推算", e)
          }
          newMatch.value.id = computeNextMatchId()
}

const filteredHistory = computed(() => {
          if (!searchQuery.value.trim()) return matchHistory.value
          const kw = searchQuery.value.toLowerCase().trim()
          return matchHistory.value.filter(record =>
            record.matchId.toLowerCase().includes(kw) ||
            record.teamA.toLowerCase().includes(kw) ||
            record.teamB.toLowerCase().includes(kw) ||
            record.assignedAdmin.toLowerCase().includes(kw) ||
            record.courtName.toLowerCase().includes(kw) ||
            (record.eventCategory && record.eventCategory.toLowerCase().includes(kw))
          )
})

let connection = null

const formatTime = (totalSeconds) => {
          const mins = Math.floor(totalSeconds / 60)
          const secs = totalSeconds % 60
          return `${mins.toString().padStart(2, '0')}:${secs.toString().padStart(2, '0')}`
}

const loadHistoryFromDb = async () => {
          try {
            const res = await fetch(`${apiBaseUrl}/api/matches/history`)
            if (!res.ok) throw new Error(`HTTP ${res.status}`)
            const data = await res.json()
            matchHistory.value = Array.isArray(data) ? data : []
          } catch (e) {
            console.error("從 Neon 撈取歷史紀錄失敗", e)
          }
}

const subscribeAndSyncCourt = async (court) => {
          if (!connection || connection.state !== signalR.HubConnectionState.Connected) return

          await connection.invoke("JoinCourt", court.courtId)
          const state = await connection.invoke("GetCourtInfo", court.courtId)

          if (isClearedBefore.value) {
            court.assignedAdmin = '尚未指派'
            court.teamA = ''
            court.teamB = ''
            court.scoreA = 0
            court.scoreB = 0
            court.setA = 0
            court.setB = 0
            court.currentSet = 1
            court.status = '準備中'
            court.elapsedSeconds = 0
            court.isSaved = false
            court.isReadyForReferee = false
            await broadcastCourtUpdate(court, { silentNoConnection: true })
            return
          }

          if (state && state.teamAName && state.teamAName !== "尚未設定隊伍 A") {
            court.matchId = state.matchId || court.matchId
            if (state.eventCategory) court.eventCategory = state.eventCategory
            if (state.round) court.round = state.round
            if (state.assignedAdmin) court.assignedAdmin = state.assignedAdmin
            court.scoreA = state.teamAScore ?? 0
            court.scoreB = state.teamBScore ?? 0
            court.setA = state.setA ?? 0
            court.setB = state.setB ?? 0
            court.currentSet = state.currentSet ?? 1
            court.teamA = state.teamAName
            court.teamB = state.teamBName
            court.status = state.status || '準備中'
            court.elapsedSeconds = state.elapsedSeconds ?? 0
            court.isSaved = matchHistory.value.some(h => h.matchId === court.matchId)
            court.isReadyForReferee = Boolean(state.isReadyForReferee)
          } else {
            await broadcastCourtUpdate(court, { silentNoConnection: true })
          }
}

onMounted(async () => {
          await refreshQrCodes()
          await loadHistoryFromDb()
          await refreshNextMatchIdFromDb()

          connection = new signalR.HubConnectionBuilder()
            .withUrl(hubUrl)
            .withAutomaticReconnect()
            .build()

          connection.on("ReceiveScoreUpdate", (state) => {
            const targetCourt = courts.value.find(c => c.courtId === state.courtId)
            if (targetCourt) {
              if (targetCourt.status === '已結束' && state.status !== '已結束') {
                targetCourt.isSaved = false
              }
              targetCourt.matchId = state.matchId
              if (state.eventCategory) targetCourt.eventCategory = state.eventCategory
              if (state.round) targetCourt.round = state.round
              if (state.assignedAdmin) targetCourt.assignedAdmin = state.assignedAdmin
              targetCourt.scoreA = state.teamAScore
              targetCourt.scoreB = state.teamBScore
              targetCourt.setA = state.setA
              targetCourt.setB = state.setB
              targetCourt.currentSet = state.currentSet
              targetCourt.server = state.server
              targetCourt.teamA = state.teamAName
              targetCourt.teamB = state.teamBName
              targetCourt.status = state.status
              targetCourt.elapsedSeconds = state.elapsedSeconds
              targetCourt.isReadyForReferee = Boolean(state.isReadyForReferee)
              newMatch.value.id = computeNextMatchId()
            }
          })

          try {
            await connection.start()
            for (const court of courts.value) {
              await subscribeAndSyncCourt(court)
            }
            newMatch.value.id = computeNextMatchId()
            console.log("大會管理端：SignalR 連線並同步場地成功！")
          } catch (err) {
            console.error("大會管理端連線失敗: ", err)
          }
})

const updateCourtCount = async (newCount) => {
          const targetCount = Math.max(1, Math.min(8, Number(newCount) || 1))
          const currentLen = courts.value.length
          if (targetCount === currentLen) return

          if (targetCount < currentLen) {
            const removedCourts = courts.value.slice(targetCount)
            const hasUnsaved = removedCourts.some(c => c.status === '已結束' && !c.isSaved)
            const hasActive = removedCourts.some(c => c.status === '進行中')

            if (hasUnsaved || hasActive) {
              const ok = confirm("⚠️ 部分即將移除的場地目前「進行中」或「已結束尚未存檔」，確定要減少場地數量嗎？")
              if (!ok) return
            }

            courts.value = courts.value.slice(0, targetCount)
          } else {
            for (let i = currentLen + 1; i <= targetCount; i++) {
              const addedCourt = createEmptyCourt(i)
              courts.value.push(addedCourt)

              if (connection && connection.state === signalR.HubConnectionState.Connected) {
                try {
                  await connection.invoke("JoinCourt", addedCourt.courtId)
                  await broadcastCourtUpdate(addedCourt, { silentNoConnection: true })
                } catch (err) {
                  console.error(`加入 ${addedCourt.courtId} 失敗:`, err)
                }
              }
            }
          }

          courtCount.value = targetCount
          localStorage.setItem(STORAGE_COURT_COUNT_KEY, String(targetCount))
          newMatch.value.id = computeNextMatchId()
}

// 僅清空「各場地運作與裁判指派總覽」及對應 matches 場地狀態；保留 match_log（已完賽歷史紀錄庫）
const clearAllGroups = async () => {
          const ok = confirm("⚠️ 確定要清空「各場地運作與裁判指派總覽」與目前場地（matches）資料嗎？\n（已完賽歷史紀錄庫 match_log 會完整保留）")
          if (!ok) return

          try {
            // 若後端有提供只清 matches 表的端點可優先呼叫，若無則透過 SignalR 更新各場地狀態
            try {
              await fetch(`${apiBaseUrl}/api/matches/clear-courts`, {
                method: 'DELETE'
              })
            } catch {
              // 若後端尚未實作獨立 clear-courts 路由，改由下方各場地廣播覆蓋狀態
            }

            isClearedBefore.value = true
            localStorage.setItem(STORAGE_CLEARED_KEY, 'true')

            for (const court of courts.value) {
              court.assignedAdmin = '尚未指派'
              court.teamA = ''
              court.teamB = ''
              court.scoreA = 0
              court.scoreB = 0
              court.setA = 0
              court.setB = 0
              court.currentSet = 1
              court.server = 'A'
              court.status = '準備中'
              court.elapsedSeconds = 0
              court.isSaved = false
              court.isReadyForReferee = false

              await broadcastCourtUpdate(court, { silentNoConnection: true })
            }

            newMatch.value.id = computeNextMatchId()
            alert("✅ 已清空各場地運作與裁判指派總覽（matches），並保留已完賽歷史紀錄庫（match_log）！")
          } catch (e) {
            console.error("清空各場地資料失敗", e)
            alert("❌ 清空各場地資料失敗，請檢查後端連線！")
          }
}

const restoreDefaultGroups = async () => {
          const ok = confirm("要重新帶入預設示範組別嗎？（不會影響已完賽歷史紀錄庫 match_log）")
          if (!ok) return

          localStorage.removeItem(STORAGE_CLEARED_KEY)
          isClearedBefore.value = false
          waitingMatches.value = getDefaultWaitingMatches()
          courts.value = getDefaultCourts(courtCount.value)

          for (const court of courts.value) {
            await subscribeAndSyncCourt(court)
          }
          newMatch.value.id = computeNextMatchId()
}

const handleTeamNameBlur = async (court) => {
          court.isReadyForReferee = false
          await broadcastCourtUpdate(court)
}

const saveMatchRecord = async (court) => {
          let winner = '平手'
          if (court.setA > court.setB) winner = court.teamA
          else if (court.setB > court.setA) winner = court.teamB
          else if (court.scoreA > court.scoreB) winner = court.teamA
          else if (court.scoreB > court.scoreA) winner = court.teamB

          const now = new Date()
          const timeString = `${now.getFullYear()}/${(now.getMonth() + 1).toString().padStart(2, '0')}/${now.getDate().toString().padStart(2, '0')} ${now.getHours().toString().padStart(2, '0')}:${now.getMinutes().toString().padStart(2, '0')}`

          const record = {
            recordId: Date.now(),
            matchId: court.matchId,
            courtId: court.courtId,
            courtName: court.name,
            assignedAdmin: court.assignedAdmin,
            teamA: court.teamA,
            teamB: court.teamB,
            scoreA: court.scoreA,
            scoreB: court.scoreB,
            setA: court.setA,
            setB: court.setB,
            winner: winner,
            duration: formatTime(court.elapsedSeconds),
            logType: 'FINISHED_RECORD',
            status: court.status,
            savedAt: timeString
          }

          try {
            const res = await fetch(`${apiBaseUrl}/api/matches/history`, {
              method: 'POST',
              headers: { 'Content-Type': 'application/json' },
              body: JSON.stringify(record)
            })
            if (!res.ok) throw new Error(`HTTP ${res.status}`)

            await loadHistoryFromDb()
            await refreshNextMatchIdFromDb()
            court.isSaved = true
            alert(`✅ 比賽紀錄已存入 Neon（match_log）！\n【${court.teamA} vs ${court.teamB}】\n勝方：${winner}`)
          } catch (e) {
            console.error("儲存歷史紀錄到 Neon 失敗", e)
            alert("❌ 儲存歷史紀錄到資料庫失敗，請檢查後端連線！")
          }
}

const deleteHistoryRecord = async (recordId) => {
          if (!confirm("確定要刪除這筆比賽紀錄嗎？")) return
          try {
            const res = await fetch(`${apiBaseUrl}/api/matches/history/${recordId}`, {
              method: 'DELETE'
            })
            if (!res.ok) throw new Error(`HTTP ${res.status}`)
            matchHistory.value = matchHistory.value.filter(r => r.recordId !== recordId)
            await refreshNextMatchIdFromDb()
          } catch (e) {
            console.error("刪除歷史紀錄失敗", e)
            alert("❌ 刪除失敗，請稍後再試")
          }
}

const clearAllHistory = async () => {
          if (!confirm("⚠️ 警告：確定要清空「所有」歷史比賽紀錄嗎？")) return
          try {
            const res = await fetch(`${apiBaseUrl}/api/matches/history`, {
              method: 'DELETE'
            })
            if (!res.ok) throw new Error(`HTTP ${res.status}`)
            matchHistory.value = []
            await refreshNextMatchIdFromDb()
          } catch (e) {
            console.error("清空歷史紀錄失敗", e)
            alert("❌ 清空失敗，請稍後再試")
          }
}

const addNewAdmin = () => {
          if (!newAdminName.value.trim()) {
            alert("請輸入裁判姓名！")
            return
          }
          availableAdmins.value.push(newAdminName.value.trim())
          newAdminName.value = ''
}

const removeAdmin = (index) => {
          availableAdmins.value.splice(index, 1)
}

const addNewEvent = () => {
          if (!newEventName.value.trim()) {
            alert("請輸入比賽項目名稱！")
            return
          }
          const name = newEventName.value.trim()
          if (!availableEvents.value.includes(name)) {
            availableEvents.value.push(name)
          }
          newMatch.value.eventCategory = name
          newEventName.value = ''
}

const removeEvent = (index) => {
          const removed = availableEvents.value[index]
          availableEvents.value.splice(index, 1)
          if (newMatch.value.eventCategory === removed) {
            newMatch.value.eventCategory = availableEvents.value[0] || ''
          }
}

const addNewMatch = () => {
          if (!newMatch.value.id || !newMatch.value.teamA || !newMatch.value.teamB) {
            alert("請完整填寫賽事代號、A隊與B隊名稱！")
            return
          }
          const trimmedId = newMatch.value.id.trim()
          const exists =
            waitingMatches.value.some(m => m.id === trimmedId) ||
            courts.value.some(c => c.matchId === trimmedId)

          if (exists) {
            alert("此賽事編號 (matchId) 已經存在！")
            return
          }

          waitingMatches.value.push({
            id: trimmedId,
            eventCategory: newMatch.value.eventCategory || availableEvents.value[0] || '男子單打',
            round: newMatch.value.round,
            teamA: newMatch.value.teamA.trim(),
            teamB: newMatch.value.teamB.trim()
          })

          localStorage.removeItem(STORAGE_CLEARED_KEY)
          isClearedBefore.value = false

          newMatch.value.id = computeNextMatchId()
          newMatch.value.teamA = ''
          newMatch.value.teamB = ''
}

const removeWaitingMatch = (index) => {
          waitingMatches.value.splice(index, 1)
          newMatch.value.id = computeNextMatchId()
}

const assignMatchToCourt = async (court, waitingMatch) => {
          if (court.status === '已結束' && !court.isSaved) {
            const proceed = confirm(`⚠️ ${court.name} 的上一場比賽尚未儲存紀錄！確定要直接覆蓋嗎？`)
            if (!proceed) return
          }

          court.matchId = waitingMatch.id
          court.eventCategory = waitingMatch.eventCategory || '男子單打'
          court.round = waitingMatch.round || '預賽 / 小組賽'
          court.teamA = waitingMatch.teamA
          court.teamB = waitingMatch.teamB
          court.scoreA = 0
          court.scoreB = 0
          court.setA = 0
          court.setB = 0
          court.currentSet = 1
          court.server = 'A'
          court.status = '準備中'
          court.elapsedSeconds = 0
          court.isSaved = false
          court.isReadyForReferee = false

          waitingMatches.value = waitingMatches.value.filter(m => m.id !== waitingMatch.id)

          await broadcastCourtUpdate(court)
          newMatch.value.id = computeNextMatchId()
}

const confirmReadyForReferee = async (court) => {
          const nameA = (court.teamA || '').trim()
          const nameB = (court.teamB || '').trim()
          if (!nameA || !nameB || nameA === '尚未設定隊伍 A' || nameB === '尚未設定隊伍 B') {
            alert("請先完整輸入 A 隊與 B 隊選手名稱！")
            return
          }

          court.teamA = nameA
          court.teamB = nameB
          if (court.status === '已結束') {
            court.scoreA = 0
            court.scoreB = 0
            court.setA = 0
            court.setB = 0
            court.currentSet = 1
            court.elapsedSeconds = 0
            court.isSaved = false
          }
          court.status = '準備中'
          court.isReadyForReferee = true

          await broadcastCourtUpdate(court)
          alert(`📣 已通知 ${court.name} 裁判端！\n選手：【${court.teamA} VS ${court.teamB}】\n裁判端現在可以點擊「▶ 開始比賽」。`)
}

const broadcastCourtUpdate = async (court, options = {}) => {
          if (connection && connection.state === signalR.HubConnectionState.Connected) {
            try {
              await connection.invoke("UpdateScore", {
                courtId: court.courtId,
                matchId: court.matchId,
                eventCategory: court.eventCategory || '男子單打',
                round: court.round || '預賽 / 小組賽',
                assignedAdmin: court.assignedAdmin || '尚未指派',
                teamAScore: court.scoreA,
                teamBScore: court.scoreB,
                setA: court.setA,
                setB: court.setB,
                currentSet: court.currentSet,
                server: court.server,
                teamAName: court.teamA || '尚未設定隊伍 A',
                teamBName: court.teamB || '尚未設定隊伍 B',
                status: court.status,
                elapsedSeconds: court.elapsedSeconds,
                isReadyForReferee: Boolean(court.isReadyForReferee)
              })
            } catch (err) {
              console.error("廣播場地更新失敗:", err)
            }
          } else if (!options.silentNoConnection) {
            alert("⚠️ SignalR 尚未連線到後端伺服器，無法同步資料！")
          }
}
</script>

<template>
    <div class="manager-container">
        <header class="header">
            <h1>📋 大會賽程點單與報名管理中心</h1>
            <p>在此統一管理裁判名單、比賽項目、選手報名登錄、場地數量、賽程點單排班與全場監控</p>
        </header>

        <div class="top-toolbar">
            <div class="toolbar-item">
                <label for="court-count-select"><strong>🏟️ 場地數量設定：</strong></label>
                <select id="court-count-select"
                        :value="courtCount"
                        @change="updateCourtCount($event.target.value)"
                        class="toolbar-select">
                    <option v-for="n in 8" :key="n" :value="n">{{ n }} 個場地</option>
                </select>
                <span class="toolbar-hint">（目前顯示 {{ courts.length }} 個場地）</span>
            </div>

            <div class="toolbar-actions">
                <button @click="clearAllGroups" class="btn-clear-groups" type="button">
                    🗑️ 清空各場地總覽
                </button>
                <button @click="restoreDefaultGroups" class="btn-restore-groups" type="button">
                    ↺ 恢復預設組別
                </button>
            </div>
        </div>

        <!-- 觀眾端與裁判端連結 & QR Code 產生區 -->
        <section class="qr-share-section">
            <div class="qr-section-header">
                <h2>📱 觀眾看板與裁判計分入口（連結與 QR Code）</h2>
                <div class="origin-editor">
                    <label for="base-origin-input">入口網域 / 區網 IP：</label>
                    <input id="base-origin-input"
                           v-model="customBaseOrigin"
                           type="text"
                           class="input-field origin-input"
                           placeholder="例如：http://192.168.1.105:5173" />
                </div>
            </div>

            <div class="qr-cards-grid">
                <!-- 觀眾端 Board 連結與 QR Code -->
                <div class="qr-card">
                    <div class="qr-card-top">
                        <div>
                            <h3>📺 觀眾端看板（Board）</h3>
                            <p class="qr-desc">觀眾掃描或點開後可自行切換想看的場地</p>
                        </div>
                        <span class="qr-badge board-badge">/board</span>
                    </div>

                    <div class="qr-body">
                        <canvas ref="boardQrCanvas" class="qr-canvas"></canvas>
                        <div class="qr-link-box">
                            <input :value="boardUrl" readonly type="text" class="input-field qr-url-input" />
                            <div class="qr-btn-row">
                                <button @click="copyLink('board', boardUrl)" class="btn-primary" type="button">
                                    {{ copiedTarget === 'board' ? '✅ 已複製' : '📋 複製觀眾連結' }}
                                </button>
                                <a :href="boardUrl" target="_blank" rel="noopener noreferrer" class="btn-open-link">
                                    ↗ 開啟看板
                                </a>
                            </div>
                        </div>
                    </div>
                </div>

                <!-- 裁判端 Admin 統一連結與 QR Code -->
                <div class="qr-card">
                    <div class="qr-card-top">
                        <div>
                            <h3>🏸 裁判端計分（Admin 統一入口）</h3>
                            <p class="qr-desc">所有裁判統一由此進入（預設第一場地），再自行選場地</p>
                        </div>
                        <span class="qr-badge admin-badge">/admin</span>
                    </div>

                    <div class="qr-body">
                        <canvas ref="adminQrCanvas" class="qr-canvas"></canvas>
                        <div class="qr-link-box">
                            <input :value="adminUrl" readonly type="text" class="input-field qr-url-input" />
                            <div class="qr-btn-row">
                                <button @click="copyLink('admin', adminUrl)" class="btn-primary" type="button">
                                    {{ copiedTarget === 'admin' ? '✅ 已複製' : '📋 複製裁判連結' }}
                                </button>
                                <a :href="adminUrl" target="_blank" rel="noopener noreferrer" class="btn-open-link">
                                    ↗ 開啟裁判頁
                                </a>
                            </div>
                        </div>
                    </div>
                </div>
            </div>
        </section>

        <section class="registration-section">
            <h2>📝 賽事基本資料登錄 (報名區)</h2>
            <div class="reg-grid">
                <div class="reg-card">
                    <h3>👤 裁判名單管理</h3>
                    <div class="form-row">
                        <input v-model="newAdminName" placeholder="例如：裁判 E (王大明)" class="input-field" type="text" />
                        <button @click="addNewAdmin" class="btn-primary" type="button">新增裁判</button>
                    </div>
                    <div class="current-list-preview">
                        <span class="preview-title">現有裁判清單：</span>
                        <div class="admin-chips">
                            <span v-for="(admin, index) in availableAdmins" :key="admin" class="chip">
                                {{ admin }}
                                <button @click="removeAdmin(index)" class="btn-delete-chip" title="刪除裁判" type="button">×</button>
                            </span>
                        </div>
                    </div>

                    <h3 class="sub-section-title">🏅 今日比賽項目管理</h3>
                    <div class="form-row">
                        <input v-model="newEventName" placeholder="例如：男單、女雙、混雙" class="input-field" type="text" />
                        <button @click="addNewEvent" class="btn-primary" type="button">新增項目</button>
                    </div>
                    <div class="current-list-preview">
                        <span class="preview-title">今日比賽項目清單：</span>
                        <div class="admin-chips">
                            <span v-for="(ev, index) in availableEvents" :key="ev" class="chip">
                                {{ ev }}
                                <button @click="removeEvent(index)" class="btn-delete-chip" title="刪除項目" type="button">×</button>
                            </span>
                        </div>
                    </div>
                </div>

                <div class="reg-card">
                    <h3>🏸 登錄選手報名與賽程</h3>
                    <div class="form-grid-mini">
                        <div>
                            <label class="mini-label">賽事代號 (自動依 DB 編號 +1)：</label>
                            <input v-model="newMatch.id" class="input-field" type="text" />
                        </div>
                        <div>
                            <label class="mini-label">比賽項目：</label>
                            <select v-model="newMatch.eventCategory" class="input-field">
                                <option v-for="ev in availableEvents" :key="ev" :value="ev">{{ ev }}</option>
                            </select>
                        </div>
                        <div>
                            <label class="mini-label">賽程階段：</label>
                            <select v-model="newMatch.round" class="input-field">
                                <option value="預賽 / 小組賽">預賽 / 小組賽</option>
                                <option value="16強賽">16強賽</option>
                                <option value="8強賽">8強賽</option>
                                <option value="準決賽">準決賽</option>
                                <option value="決賽 / 銅牌戰">決賽 / 銅牌戰</option>
                            </select>
                        </div>
                        <div>
                            <label class="mini-label">預覽顯示：</label>
                            <div class="preview-pill">{{ newMatch.eventCategory || '未選項目' }} {{ newMatch.round }}</div>
                        </div>
                        <input v-model="newMatch.teamA" placeholder="A隊 選手姓名" class="input-field" type="text" />
                        <input v-model="newMatch.teamB" placeholder="B隊 選手姓名" class="input-field" type="text" />
                    </div>
                    <button @click="addNewMatch" class="btn-success" type="button">加入等待點單池</button>
                </div>
            </div>
        </section>

        <div class="manager-layout">
            <section class="queue-section">
                <h2>📥 賽程點單等待區</h2>
                <div v-if="waitingMatches.length === 0" class="empty-queue">
                    目前等待區無組別，可透過上方「登錄選手報名與賽程」新增或「恢復預設組別」
                </div>

                <div v-for="(match, index) in waitingMatches" :key="match.id" class="queue-card">
                    <div class="queue-card-header">
                        <span class="match-meta">【{{ match.eventCategory }} · {{ match.round }}】ID: {{ match.id }}</span>
                        <button @click="removeWaitingMatch(index)" class="btn-delete-match" type="button">刪除</button>
                    </div>
                    <div class="match-vs">{{ match.teamA }} <span class="vs">VS</span> {{ match.teamB }}</div>

                    <div class="assign-actions">
                        <div class="assign-label">排入場地：</div>
                        <div class="btn-group">
                            <button v-for="(court, idx) in courts"
                                    :key="court.courtId"
                                    @click="assignMatchToCourt(court, match)"
                                    class="btn-assign"
                                    type="button">
                                C{{ idx + 1 }}
                            </button>
                        </div>
                    </div>
                </div>
            </section>

            <section class="courts-section">
                <h2>🏟️ 各場地運作與裁判指派總覽</h2>
                <div class="courts-grid">
                    <div v-for="court in courts"
                         :key="court.courtId"
                         class="court-card"
                         :class="{ 'card-finished': court.status === '已結束' }">
                        <div class="court-header">
                            <span class="court-title">{{ court.name }}</span>
                            <div class="header-right">
                                <span class="event-pill">{{ court.eventCategory }} · {{ court.round }}</span>
                                <span class="court-timer">⏱️ {{ formatTime(court.elapsedSeconds) }}</span>
                                <span class="badge">{{ court.matchId }}</span>
                            </div>
                        </div>

                        <div class="admin-assign-box">
                            <label>執法裁判：</label>
                            <select v-model="court.assignedAdmin" class="admin-select">
                                <option value="尚未指派">-- 尚未指派裁判 --</option>
                                <option v-for="admin in availableAdmins" :key="admin" :value="admin">{{ admin }}</option>
                            </select>
                        </div>

                        <div class="teams-edit-area">
                            <div class="team-input-group">
                                <label>A隊：</label>
                                <input v-model="court.teamA"
                                       placeholder="尚未設定 A隊"
                                       @input="court.isReadyForReferee = false"
                                       @blur="handleTeamNameBlur(court)"
                                       class="input-field"
                                       type="text" />
                                <span class="set-badge">{{ court.setA }} 局</span>
                                <span class="score-display">{{ court.scoreA }} 分</span>
                            </div>
                            <div class="team-input-group">
                                <label>B隊：</label>
                                <input v-model="court.teamB"
                                       placeholder="尚未設定 B隊"
                                       @input="court.isReadyForReferee = false"
                                       @blur="handleTeamNameBlur(court)"
                                       class="input-field"
                                       type="text" />
                                <span class="set-badge">{{ court.setB }} 局</span>
                                <span class="score-display">{{ court.scoreB }} 分</span>
                            </div>
                        </div>

                        <div class="court-ready-bar">
                            <button @click="confirmReadyForReferee(court)" class="btn-ready-referee" type="button">
                                📣 確認準備好（通知裁判開始）
                            </button>
                            <span v-if="court.isReadyForReferee && court.status === '準備中'" class="ready-badge">
                                ✅ 已通知裁判可開始比賽
                            </span>
                        </div>

                        <div class="court-footer">
                            <div class="footer-left">
                                <span>第 {{ court.currentSet }} 局</span>
                                <span class="status-live" :class="court.status">{{ court.status }}</span>
                            </div>

                            <div class="footer-right" v-if="court.status === '已結束'">
                                <button v-if="!court.isSaved" @click="saveMatchRecord(court)" class="btn-save-record" type="button">
                                    💾 儲存比賽紀錄
                                </button>
                                <span v-else class="saved-badge">✅ 已存入紀錄</span>
                            </div>
                        </div>
                    </div>
                </div>
            </section>
        </div>

        <section class="history-section">
            <div class="history-header">
                <div>
                    <h2>🏆 已完賽歷史紀錄庫 ({{ matchHistory.length }} 筆)</h2>
                    <p class="history-subtitle">所有已儲存的完賽成績皆保留於 Neon 資料庫（match_log），可隨時透過選手、裁判或賽事代號搜尋</p>
                </div>
                <div class="history-controls">
                    <input v-model="searchQuery" type="text" placeholder="🔍 搜尋選手、裁判或 match_id..." class="search-input" />
                    <button v-if="matchHistory.length > 0" @click="clearAllHistory" class="btn-clear-all" type="button">清空全部</button>
                </div>
            </div>

            <div v-if="matchHistory.length === 0" class="empty-history">
                目前尚無已儲存的比賽紀錄。當場地比賽「已結束」時，點擊右下角的「💾 儲存比賽紀錄」即可歸檔至 Neon！
            </div>

            <div v-else-if="filteredHistory.length === 0" class="empty-history">
                找不到符合「{{ searchQuery }}」的比賽紀錄。
            </div>

            <div v-else class="table-responsive">
                <table class="history-table">
                    <thead>
                        <tr>
                            <th>存檔時間</th>
                            <th>賽事代號 / 場地</th>
                            <th>對戰組合</th>
                            <th>最終局數 / 比分</th>
                            <th>勝方</th>
                            <th>耗時</th>
                            <th>執法裁判</th>
                            <th>操作</th>
                        </tr>
                    </thead>
                    <tbody>
                        <tr v-for="record in filteredHistory" :key="record.recordId">
                            <td class="time-col">{{ record.savedAt }}</td>
                            <td>
                                <span class="badge">{{ record.matchId }}</span>
                                <div class="court-sub">{{ record.courtName.split(' ')[0] }}</div>
                            </td>
                            <td class="teams-col">
                                <span :class="{ 'winner-text': record.winner === record.teamA }">{{ record.teamA }}</span>
                                <span class="vs-small">VS</span>
                                <span :class="{ 'winner-text': record.winner === record.teamB }">{{ record.teamB }}</span>
                            </td>
                            <td class="score-col">
                                <div class="set-score">{{ record.setA }} : {{ record.setB }} (局)</div>
                                <div class="point-score">末局 {{ record.scoreA }} : {{ record.scoreB }}</div>
                            </td>
                            <td><span class="winner-badge">👑 {{ record.winner }}</span></td>
                            <td class="duration-col">{{ record.duration }}</td>
                            <td class="admin-col">{{ record.assignedAdmin }}</td>
                            <td><button @click="deleteHistoryRecord(record.recordId)" class="btn-delete-row" type="button">刪除</button></td>
                        </tr>
                    </tbody>
                </table>
            </div>
        </section>
    </div>
</template>

<style scoped>
    .manager-container {
        max-width: 1300px;
        margin: 20px auto;
        padding: 25px;
        background: #f1f5f9;
        border-radius: 16px;
        font-family: sans-serif;
    }

    .header {
        text-align: center;
        margin-bottom: 18px;
    }

    .top-toolbar {
        background: white;
        padding: 14px 20px;
        border-radius: 12px;
        box-shadow: 0 2px 8px rgba(0, 0, 0, 0.05);
        margin-bottom: 20px;
        display: flex;
        justify-content: space-between;
        align-items: center;
        flex-wrap: wrap;
        gap: 12px;
    }

    .toolbar-item {
        display: flex;
        align-items: center;
        gap: 10px;
        color: #1e293b;
    }

    .toolbar-select {
        padding: 6px 12px;
        border: 1px solid #cbd5e1;
        border-radius: 8px;
        font-size: 14px;
        font-weight: bold;
        background: #f8fafc;
        color: #0f172a;
    }

    .toolbar-hint {
        font-size: 12px;
        color: #64748b;
    }

    .toolbar-actions {
        display: flex;
        gap: 10px;
        flex-wrap: wrap;
    }

    .btn-clear-groups {
        background: #ef4444;
        color: white;
        border: none;
        padding: 8px 14px;
        border-radius: 8px;
        font-size: 13px;
        font-weight: bold;
        cursor: pointer;
    }

        .btn-clear-groups:hover {
            background: #dc2626;
        }

    .btn-restore-groups {
        background: #e2e8f0;
        color: #334155;
        border: none;
        padding: 8px 14px;
        border-radius: 8px;
        font-size: 13px;
        font-weight: bold;
        cursor: pointer;
    }

        .btn-restore-groups:hover {
            background: #cbd5e1;
        }

    /* QR Code 分享區塊 */
    .qr-share-section {
        background: white;
        padding: 20px;
        border-radius: 12px;
        box-shadow: 0 2px 8px rgba(0, 0, 0, 0.05);
        margin-bottom: 24px;
    }

    .qr-section-header {
        display: flex;
        justify-content: space-between;
        align-items: center;
        flex-wrap: wrap;
        gap: 12px;
        margin-bottom: 16px;
    }

        .qr-section-header h2 {
            margin: 0;
            font-size: 18px;
            color: #1e293b;
        }

    .origin-editor {
        display: flex;
        align-items: center;
        gap: 8px;
        font-size: 13px;
        color: #334155;
        font-weight: bold;
    }

    .origin-input {
        width: 260px;
        font-family: monospace;
        font-size: 13px;
    }

    .qr-cards-grid {
        display: grid;
        grid-template-columns: 1fr 1fr;
        gap: 20px;
    }

    .qr-card {
        background: #f8fafc;
        border: 1px solid #e2e8f0;
        border-radius: 12px;
        padding: 16px;
    }

    .qr-card-top {
        display: flex;
        justify-content: space-between;
        align-items: flex-start;
        gap: 10px;
        margin-bottom: 12px;
    }

        .qr-card-top h3 {
            margin: 0 0 4px 0;
            font-size: 16px;
            color: #0f172a;
        }

    .qr-desc {
        margin: 0;
        font-size: 12px;
        color: #64748b;
    }

    .qr-badge {
        padding: 3px 8px;
        border-radius: 6px;
        font-size: 12px;
        font-family: monospace;
        font-weight: bold;
    }

    .board-badge {
        background: #e0f2fe;
        color: #0369a1;
    }

    .admin-badge {
        background: #dcfce7;
        color: #15803d;
    }

    .qr-body {
        display: flex;
        align-items: center;
        gap: 16px;
        flex-wrap: wrap;
    }

    .qr-canvas {
        width: 132px;
        height: 132px;
        border: 1px solid #cbd5e1;
        border-radius: 8px;
        background: #ffffff;
        flex-shrink: 0;
    }

    .qr-link-box {
        flex: 1;
        min-width: 200px;
        display: flex;
        flex-direction: column;
        gap: 10px;
    }

    .qr-url-input {
        font-family: monospace;
        font-size: 13px;
        background: #ffffff;
        color: #0f172a;
    }

    .qr-btn-row {
        display: flex;
        gap: 8px;
        flex-wrap: wrap;
    }

    .btn-open-link {
        display: inline-flex;
        align-items: center;
        justify-content: center;
        background: #0f172a;
        color: white;
        text-decoration: none;
        padding: 6px 12px;
        border-radius: 6px;
        font-size: 13px;
        font-weight: bold;
    }

        .btn-open-link:hover {
            background: #1e293b;
        }

    .registration-section {
        background: white;
        padding: 20px;
        border-radius: 12px;
        box-shadow: 0 2px 8px rgba(0, 0, 0, 0.05);
        margin-bottom: 24px;
    }

        .registration-section h2 {
            margin-top: 0;
            font-size: 18px;
            color: #1e293b;
            margin-bottom: 15px;
        }

    .reg-grid {
        display: grid;
        grid-template-columns: 1fr 1fr;
        gap: 20px;
    }

    .reg-card {
        background: #f8fafc;
        padding: 15px;
        border-radius: 8px;
        border: 1px solid #e2e8f0;
    }

        .reg-card h3 {
            margin-top: 0;
            font-size: 15px;
            color: #334155;
            margin-bottom: 10px;
        }

    .sub-section-title {
        margin-top: 16px !important;
        padding-top: 12px;
        border-top: 1px dashed #cbd5e1;
    }

    .form-row {
        display: flex;
        gap: 8px;
        margin-bottom: 10px;
    }

    .form-grid-mini {
        display: grid;
        grid-template-columns: 1fr 1fr;
        gap: 8px;
        margin-bottom: 10px;
    }

    .mini-label {
        font-size: 11px;
        color: #64748b;
        display: block;
        margin-bottom: 2px;
    }

    .preview-pill {
        padding: 6px 10px;
        background: #e0f2fe;
        color: #0369a1;
        border-radius: 6px;
        font-size: 13px;
        font-weight: bold;
    }

    .input-field {
        padding: 6px 10px;
        border: 1px solid #cbd5e1;
        border-radius: 6px;
        font-size: 14px;
        background: white;
        width: 100%;
        box-sizing: border-box;
    }

    .btn-primary {
        background: #3b82f6;
        color: white;
        border: none;
        padding: 6px 14px;
        border-radius: 6px;
        cursor: pointer;
        font-weight: bold;
        white-space: nowrap;
    }

    .btn-success {
        background: #22c55e;
        color: white;
        border: none;
        padding: 8px 14px;
        border-radius: 6px;
        cursor: pointer;
        font-weight: bold;
        width: 100%;
        margin-top: 5px;
    }

    .current-list-preview {
        margin-top: 10px;
    }

    .preview-title {
        font-size: 12px;
        color: #64748b;
        font-weight: bold;
        display: block;
        margin-bottom: 6px;
    }

    .admin-chips {
        display: flex;
        flex-wrap: wrap;
        gap: 6px;
    }

    .chip {
        background: #e2e8f0;
        color: #334155;
        padding: 3px 8px;
        border-radius: 6px;
        font-size: 12px;
        display: inline-flex;
        align-items: center;
        gap: 4px;
    }

    .btn-delete-chip {
        background: #ef4444;
        color: white;
        border: none;
        border-radius: 50%;
        width: 16px;
        height: 16px;
        font-size: 10px;
        cursor: pointer;
        display: flex;
        align-items: center;
        justify-content: center;
        padding: 0;
    }

    .manager-layout {
        display: grid;
        grid-template-columns: 1fr 2fr;
        gap: 24px;
        margin-bottom: 24px;
    }

    .queue-section {
        background: white;
        padding: 20px;
        border-radius: 12px;
        box-shadow: 0 2px 8px rgba(0, 0, 0, 0.05);
        height: fit-content;
    }

    .empty-queue {
        color: #94a3b8;
        text-align: center;
        padding: 20px;
        font-size: 14px;
    }

    .queue-card {
        background: #f8fafc;
        border: 1px solid #e2e8f0;
        padding: 12px;
        border-radius: 8px;
        margin-bottom: 12px;
    }

    .queue-card-header {
        display: flex;
        justify-content: space-between;
        align-items: center;
        margin-bottom: 4px;
    }

    .match-meta {
        font-size: 12px;
        color: #64748b;
        font-weight: bold;
    }

    .btn-delete-match {
        background: #fee2e2;
        color: #ef4444;
        border: none;
        padding: 2px 6px;
        border-radius: 4px;
        font-size: 11px;
        cursor: pointer;
        font-weight: bold;
    }

    .match-vs {
        font-weight: bold;
        font-size: 15px;
        color: #1e293b;
        margin-bottom: 10px;
    }

    .vs {
        color: #ef4444;
        font-size: 12px;
        margin: 0 4px;
    }

    .assign-actions {
        display: flex;
        flex-direction: column;
        gap: 6px;
    }

    .assign-label {
        font-size: 12px;
        color: #475569;
    }

    .btn-group {
        display: flex;
        flex-wrap: wrap;
        gap: 4px;
    }

    .btn-assign {
        background-color: #3b82f6;
        color: white;
        border: none;
        padding: 5px 8px;
        border-radius: 6px;
        font-size: 12px;
        cursor: pointer;
        flex: 1 1 22%;
    }

    .courts-section h2 {
        margin-top: 0;
        margin-bottom: 15px;
        font-size: 18px;
        color: #334155;
    }

    .courts-grid {
        display: flex;
        flex-direction: column;
        gap: 16px;
    }

    .court-card {
        background: white;
        padding: 18px;
        border-radius: 12px;
        box-shadow: 0 2px 8px rgba(0, 0, 0, 0.05);
        border-left: 5px solid #3b82f6;
        transition: all 0.2s;
    }

        .court-card.card-finished {
            border-left-color: #ef4444;
            background: #fffafb;
        }

    .court-header {
        display: flex;
        justify-content: space-between;
        align-items: center;
        flex-wrap: wrap;
        gap: 8px;
        margin-bottom: 10px;
        font-weight: bold;
    }

    .header-right {
        display: flex;
        align-items: center;
        flex-wrap: wrap;
        gap: 8px;
    }

    .event-pill {
        background: #ede9fe;
        color: #5b21b6;
        padding: 2px 8px;
        border-radius: 6px;
        font-size: 12px;
        font-weight: bold;
    }

    .badge {
        background: #e2e8f0;
        color: #475569;
        padding: 2px 8px;
        border-radius: 6px;
        font-size: 12px;
        font-weight: bold;
    }

    .court-timer {
        font-size: 13px;
        font-family: monospace;
        font-weight: bold;
        color: #0284c7;
        background: #e0f2fe;
        padding: 2px 6px;
        border-radius: 4px;
    }

    .admin-assign-box {
        display: flex;
        align-items: center;
        gap: 8px;
        margin-bottom: 12px;
        background: #f8fafc;
        padding: 8px;
        border-radius: 6px;
    }

        .admin-assign-box label {
            font-size: 13px;
            font-weight: bold;
            color: #0f172a;
        }

    .admin-select {
        flex: 1;
        padding: 4px 8px;
        border-radius: 6px;
        border: 1px solid #cbd5e1;
        font-size: 13px;
        background: white;
    }

    .teams-edit-area {
        display: flex;
        flex-direction: column;
        gap: 8px;
        margin-bottom: 10px;
    }

    .team-input-group {
        display: flex;
        align-items: center;
        gap: 8px;
    }

        .team-input-group label {
            width: 40px;
            font-weight: bold;
            color: #475569;
            font-size: 14px;
        }

    .set-badge {
        background: #fef3c7;
        color: #b45309;
        padding: 2px 6px;
        border-radius: 4px;
        font-size: 12px;
        font-weight: bold;
        white-space: nowrap;
    }

    .score-display {
        font-weight: bold;
        font-size: 16px;
        color: #0f172a;
        width: 50px;
        text-align: right;
    }

    .court-ready-bar {
        display: flex;
        align-items: center;
        flex-wrap: wrap;
        gap: 10px;
        margin-bottom: 10px;
        padding-top: 4px;
    }

    .btn-ready-referee {
        background: #0ea5e9;
        color: white;
        border: none;
        padding: 6px 12px;
        border-radius: 6px;
        font-size: 12px;
        font-weight: bold;
        cursor: pointer;
    }

        .btn-ready-referee:hover {
            background: #0284c7;
        }

    .ready-badge {
        background: #e0f2fe;
        color: #0369a1;
        font-size: 12px;
        font-weight: bold;
        padding: 4px 10px;
        border-radius: 6px;
    }

    .court-footer {
        display: flex;
        justify-content: space-between;
        align-items: center;
        font-size: 12px;
        color: #64748b;
        border-top: 1px solid #f1f5f9;
        padding-top: 10px;
        min-height: 28px;
    }

    .footer-left {
        display: flex;
        align-items: center;
        gap: 10px;
    }

    .status-live {
        font-weight: bold;
        padding: 3px 8px;
        border-radius: 4px;
        background: #cbd5e1;
        color: #334155;
    }

        .status-live.進行中 {
            background: #dcfce7;
            color: #16a34a;
        }

        .status-live.已結束 {
            background: #fee2e2;
            color: #dc2626;
        }

        .status-live.中場暫停 {
            background: #fef3c7;
            color: #d97706;
        }

    .btn-save-record {
        background: #f59e0b;
        color: white;
        border: none;
        padding: 5px 12px;
        border-radius: 6px;
        font-size: 12px;
        font-weight: bold;
        cursor: pointer;
        box-shadow: 0 2px 4px rgba(245, 158, 11, 0.3);
    }

        .btn-save-record:hover {
            background: #d97706;
        }

    .saved-badge {
        color: #16a34a;
        font-weight: bold;
        font-size: 12px;
        background: #dcfce7;
        padding: 4px 10px;
        border-radius: 6px;
    }

    .history-section {
        background: white;
        padding: 22px;
        border-radius: 12px;
        box-shadow: 0 2px 8px rgba(0, 0, 0, 0.05);
        margin-bottom: 24px;
    }

    .history-header {
        display: flex;
        justify-content: space-between;
        align-items: flex-end;
        flex-wrap: wrap;
        gap: 15px;
        margin-bottom: 18px;
        border-bottom: 2px solid #f1f5f9;
        padding-bottom: 14px;
    }

        .history-header h2 {
            margin: 0 0 4px 0;
            font-size: 18px;
            color: #1e293b;
        }

    .history-subtitle {
        margin: 0;
        font-size: 13px;
        color: #64748b;
    }

    .history-controls {
        display: flex;
        gap: 10px;
        align-items: center;
    }

    .search-input {
        padding: 8px 14px;
        border: 1px solid #cbd5e1;
        border-radius: 8px;
        font-size: 14px;
        width: 260px;
        outline: none;
    }

    .btn-clear-all {
        background: #f1f5f9;
        color: #ef4444;
        border: 1px solid #fecaca;
        padding: 8px 12px;
        border-radius: 8px;
        font-size: 13px;
        cursor: pointer;
        font-weight: bold;
    }

    .empty-history {
        text-align: center;
        padding: 30px;
        color: #94a3b8;
        font-size: 14px;
        background: #f8fafc;
        border-radius: 8px;
        border: 1px dashed #cbd5e1;
    }

    .table-responsive {
        overflow-x: auto;
    }

    .history-table {
        width: 100%;
        border-collapse: collapse;
        font-size: 14px;
        text-align: left;
    }

        .history-table th {
            background: #f8fafc;
            color: #475569;
            font-weight: bold;
            padding: 12px;
            border-bottom: 2px solid #e2e8f0;
            white-space: nowrap;
        }

        .history-table td {
            padding: 12px;
            border-bottom: 1px solid #f1f5f9;
            vertical-align: middle;
        }

    .time-col {
        font-size: 12px;
        color: #64748b;
        font-family: monospace;
        white-space: nowrap;
    }

    .court-sub {
        font-size: 11px;
        color: #64748b;
        margin-top: 2px;
    }

    .teams-col {
        font-weight: bold;
        color: #1e293b;
    }

    .winner-text {
        color: #d97706;
        text-decoration: underline;
    }

    .vs-small {
        color: #94a3b8;
        font-size: 11px;
        margin: 0 6px;
        font-weight: normal;
    }

    .set-score {
        font-weight: bold;
        color: #0f172a;
    }

    .point-score {
        font-size: 12px;
        color: #64748b;
    }

    .winner-badge {
        background: #fef3c7;
        color: #b45309;
        padding: 4px 8px;
        border-radius: 6px;
        font-weight: bold;
        font-size: 12px;
        white-space: nowrap;
    }

    .duration-col {
        font-family: monospace;
        color: #0284c7;
        font-weight: bold;
    }

    .admin-col {
        font-size: 13px;
        color: #475569;
    }

    .btn-delete-row {
        background: transparent;
        color: #ef4444;
        border: 1px solid #fca5a5;
        padding: 4px 8px;
        border-radius: 4px;
        font-size: 12px;
        cursor: pointer;
    }

        .btn-delete-row:hover {
            background: #ef4444;
            color: white;
        }

    @media (max-width: 900px) {
        .qr-cards-grid,
        .reg-grid,
        .manager-layout {
            grid-template-columns: 1fr;
        }
    }
</style>