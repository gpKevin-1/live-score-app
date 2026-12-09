<script setup>
import { RouterLink, RouterView } from 'vue-router'
</script>

<template>
  <div class="app-wrapper">
    <!-- 全域導航列：方便切換不同視角 -->
    <nav class="global-navbar">
      <div class="nav-brand">🏸 智能羽球賽事同步系統</div>
      <!--<div class="nav-links">
        <RouterLink to="/manager" class="nav-btn">📋 大會管理統籌端</RouterLink>
        <RouterLink to="/admin" class="nav-btn">⚡ 裁判計分端</RouterLink>
        <RouterLink to="/board" class="nav-btn">🏆 觀眾大看板端</RouterLink>
      </div>-->
    </nav>

    <!-- 路由視圖切換區 -->
    <main class="main-content">
      <RouterView />
    </main>
  </div>
</template>

<style>
body {
  margin: 0;
  background-color: #f1f5f9;
  font-family: 'Segoe UI', Tahoma, Geneva, Verdana, sans-serif;
}

.app-wrapper {
  min-height: 100vh;
  display: flex;
  flex-direction: column;
}

.global-navbar {
  background-color: #0f172a;
  color: white;
  padding: 12px 24px;
  display: flex;
  justify-content: space-between;
  align-items: center;
  box-shadow: 0 2px 10px rgba(0,0,0,0.1);
}

.nav-brand {
  font-weight: bold;
  font-size: 18px;
}

.nav-links {
  display: flex;
  gap: 12px;
}

.nav-btn {
  background-color: #1e293b;
  color: #cbd5e1;
  text-decoration: none;
  padding: 8px 16px;
  border-radius: 8px;
  font-size: 14px;
  font-weight: 600;
  transition: all 0.2s;
}

.nav-btn:hover {
  background-color: #334155;
  color: white;
}

/* 當前啟用的路由按鈕樣式 */
.nav-btn.router-link-active {
  background-color: #3b82f6;
  color: white;
}

.main-content {
  flex: 1;
  padding: 20px;
}
</style>