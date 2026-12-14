const $ = id => document.getElementById(id);
async function api(url, options={}) {
  const res = await fetch(url, {credentials:"same-origin", headers:{"Content-Type":"application/json", ...(options.headers||{})}, ...options});
  let data={}; try{data=await res.json()}catch{}
  if(!res.ok) throw new Error(data.message || (res.status===401?"اسم المستخدم أو كلمة المرور غير صحيحة.":"حصل خطأ، حاول مرة تانية."));
  return data;
}
function show(view){["loginView","adminView","clientView"].forEach(id=>$(id).classList.toggle("hidden",id!==view));$("logout").classList.toggle("hidden",view==="loginView");}
function esc(s){return String(s??"").replace(/[&<>"']/g,c=>({"&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;","'":"&#39;"}[c]));}
function dateText(v){return v?new Date(v).toLocaleDateString("ar-EG"):"بدون تاريخ";}
async function boot(){
 try{const me=await api("/api/me");if(me.role==="Admin"){show("adminView");await loadClients()}else{show("clientView");$("clientWelcome").textContent=`أهلاً ${me.name}`;$("remaining").textContent=me.remainingSessions;await loadProfile();await loadVideos();await loadNutrition()}}
 catch{show("loginView")}
}
$("loginForm").addEventListener("submit",async e=>{e.preventDefault();$("loginMsg").textContent="جاري الدخول...";try{await api("/api/login",{method:"POST",body:JSON.stringify({username:$("username").value,password:$("password").value})});await boot()}catch(err){$("loginMsg").textContent=err.message}});
$("logout").addEventListener("click",async()=>{await api("/api/logout",{method:"POST"});show("loginView")});
async function loadClients(){
 const clients=await api("/api/admin/clients");$("clientCount").textContent=clients.length;
 const opts=clients.map(c=>`<option value="${c.id}">${esc(c.name)} — ${esc(c.username)}</option>`).join("");
 $("videoClient").innerHTML=opts;$("planClient").innerHTML=opts;
 $("clientsBody").innerHTML=clients.map(c=>{const p=c.profile||{};const profile=[p.age?`السن ${p.age}`:"",p.heightCm?`الطول ${p.heightCm} سم`:"",p.weightKg?`الوزن ${p.weightKg} كجم`:"",p.goal||""].filter(Boolean).join(" • ")||"لم يملأ البيانات";return `<tr><td>${esc(c.name)}<br><small>${esc(c.username)}</small></td><td>${c.remainingSessions}</td><td>${esc(profile)}</td><td>${dateText(c.subscriptionEnd)}<br>${c.enabled?"نشط":"موقوف"}</td><td><button onclick="attendance('${c.id}')">حضور</button><button onclick="renew('${c.id}')">تجديد</button><button onclick="toggle('${c.id}')">${c.enabled?"إيقاف":"تفعيل"}</button><button onclick="editNutrition('${c.id}')">عرض النظام</button></td></tr>`}).join("")||'<tr><td colspan="5">لا يوجد عملاء حتى الآن.</td></tr>';
}
$("clientForm").addEventListener("submit",async e=>{e.preventDefault();$("clientMsg").textContent="";try{await api("/api/admin/clients",{method:"POST",body:JSON.stringify({name:$("clientName").value,username:$("clientUsername").value,password:$("clientPassword").value,sessions:Number($("clientSessions").value),endDate:$("clientEnd").value||null})});$("clientForm").reset();$("clientSessions").value=12;$("clientMsg").textContent="تمت إضافة العميل.";await loadClients()}catch(err){$("clientMsg").textContent=err.message}});
window.attendance=async id=>{if(!confirm("تأكيد تسجيل الحضور وخصم حصة؟"))return;try{await api(`/api/admin/clients/${id}/attendance`,{method:"POST"});await loadClients()}catch(e){alert(e.message)}};
window.renew=async id=>{const sessions=Number(prompt("عدد الحصص الجديدة:","12"));if(!Number.isInteger(sessions)||sessions<1)return;const end=prompt("تاريخ الانتهاء YYYY-MM-DD (اتركه فارغًا بدون تاريخ):","");try{await api(`/api/admin/clients/${id}/renew`,{method:"POST",body:JSON.stringify({sessions,endDate:end?new Date(end+"T23:59:59").toISOString():null})});await loadClients()}catch(e){alert(e.message)}};
window.toggle=async id=>{try{await api(`/api/admin/clients/${id}/toggle`,{method:"POST"});await loadClients()}catch(e){alert(e.message)}};
window.editNutrition=async id=>{$("planClient").value=id;const clients=await api("/api/admin/clients");const c=clients.find(x=>x.id===id);$("nutritionPlan").value=c?.nutritionPlan||"";$("nutritionPlan").scrollIntoView({behavior:"smooth",block:"center"})};
$("savePlan").addEventListener("click",async()=>{const id=$("planClient").value;if(!id){$("planMsg").textContent="أضف عميل أولاً.";return}try{await api(`/api/admin/clients/${id}/nutrition`,{method:"POST",body:JSON.stringify({plan:$("nutritionPlan").value})});$("planMsg").textContent="تم حفظ النظام الغذائي للعميل.";await loadClients()}catch(e){$("planMsg").textContent=e.message}});
$("videoForm").addEventListener("submit",async e=>{e.preventDefault();const msg=$("videoMsg");msg.textContent="جاري رفع الفيديو...";const form=new FormData();form.append("title",$("videoTitle").value);form.append("file",$("videoFile").files[0]);try{const res=await fetch(`/api/admin/clients/${$("videoClient").value}/videos`,{method:"POST",body:form,credentials:"same-origin"});const data=await res.json();if(!res.ok)throw new Error(data.message||"فشل رفع الفيديو");msg.textContent=data.message;$("videoForm").reset();await loadClients()}catch(e){msg.textContent=e.message}});
async function loadProfile(){const p=await api("/api/me/profile");$("age").value=p.age??"";$("sex").value=p.sex??"";$("height").value=p.heightCm??"";$("weight").value=p.weightKg??"";$("activity").value=p.activity??"";$("goal").value=p.goal??"";$("trainingDays").value=p.trainingDays??"";$("foodPreferences").value=p.foodPreferences??"";$("avoidFoods").value=p.avoidFoods??"";$("profileNotes").value=p.notes??""}
$("profileForm").addEventListener("submit",async e=>{e.preventDefault();const profile={age:Number($("age").value),sex:$("sex").value,heightCm:Number($("height").value),weightKg:Number($("weight").value),activity:$("activity").value,goal:$("goal").value,trainingDays:$("trainingDays").value?Number($("trainingDays").value):null,foodPreferences:$("foodPreferences").value,avoidFoods:$("avoidFoods").value,notes:$("profileNotes").value};try{const r=await api("/api/me/profile",{method:"PUT",body:JSON.stringify(profile)});$("profileMsg").textContent=r.message}catch(e){$("profileMsg").textContent=e.message}});
async function loadNutrition(){const plan=await api("/api/me/nutrition");$("myNutrition").textContent=plan||"المدرب لم يضف نظامك الغذائي بعد."}
async function loadVideos(){const videos=await api("/api/me/videos");$("videos").innerHTML=videos.map(v=>`<div class="video"><b>${esc(v.title)}</b><video controls preload="metadata"><source src="${esc(v.url)}"></video></div>`).join("")||'<p class="muted">المدرب لم يضف فيديوهات ليك لسه.</p>'}
boot();
