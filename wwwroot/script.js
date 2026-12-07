document.addEventListener("DOMContentLoaded", () => {

  // ========== أدوات مساعدة ==========

  // إرسال بيانات JSON إلى الخادم وإرجاع النتيجة بشكل موحّد
  async function postJson(url, data) {
    try {
      const response = await fetch(url, {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(data || {}),
      });

      if (response.status === 429) {
        return { ok: false, message: "محاولات كثيرة، انتظر دقيقة ثم حاول مرة أخرى." };
      }

      let result = {};
      try {
        result = await response.json();
      } catch {
        // لا يوجد JSON في الرد
      }
      return { ok: response.ok, message: result.message || "حدث خطأ غير متوقع.", data: result };
    } catch {
      return { ok: false, message: "تعذر الاتصال بالخادم، حاول مرة أخرى." };
    }
  }

  // عرض رسالة تحت النموذج
  function showStatus(form, text, isError) {
    const status = form.querySelector("[role='status']");
    if (!status) return;
    status.textContent = text;
    status.style.color = isError ? "#c62828" : "";
  }

  // تحويل الأرقام العربية والفارسية إلى أرقام إنجليزية (مثلاً ٠١٠ ← 010)
  function normalizeDigits(text) {
    return text
      .replace(/[٠-٩]/g, (d) => String("٠١٢٣٤٥٦٧٨٩".indexOf(d)))
      .replace(/[۰-۹]/g, (d) => String("۰۱۲۳۴۵۶۷۸۹".indexOf(d)));
  }

  // ========== 1) تمرير سلس وتمييز الرابط النشط ==========

  const navLinks = document.querySelectorAll("nav a[href^='#']");

  navLinks.forEach((link) => {
    link.addEventListener("click", (event) => {
      event.preventDefault();
      const target = document.querySelector(link.getAttribute("href"));
      if (target) {
        target.scrollIntoView({ behavior: "smooth", block: "start" });
      }
    });
  });

  // القسم الذي يعبر منتصف الشاشة هو القسم النشط
  const sections = document.querySelectorAll("main section[id]");

  const observer = new IntersectionObserver(
    (entries) => {
      entries.forEach((entry) => {
        if (entry.isIntersecting) {
          navLinks.forEach((link) => {
            link.classList.toggle(
              "active",
              link.getAttribute("href") === `#${entry.target.id}`
            );
          });
        }
      });
    },
    { rootMargin: "-45% 0px -50% 0px", threshold: 0 }
  );

  sections.forEach((section) => observer.observe(section));

  // ========== 2) نموذج التواصل ==========

  const contactForm = document.getElementById("contact-form");

  contactForm.addEventListener("submit", async (event) => {
    event.preventDefault();

    const name = contactForm.elements["name"].value.trim();
    const email = contactForm.elements["email"].value.trim();
    const message = contactForm.elements["message"].value.trim();

    if (name.length < 2) return showStatus(contactForm, "من فضلك أدخل اسماً صحيحاً.", true);
    if (message.length < 5) return showStatus(contactForm, "الرسالة قصيرة جداً.", true);

    const result = await postJson("/api/contact", { name, email, message });
    showStatus(contactForm, result.message, !result.ok);
    if (result.ok) contactForm.reset();
  });

  // ========== 3) الحساب: تسجيل دخول / إنشاء حساب / خروج ==========

  const authBox = document.getElementById("auth-box");
  const userBox = document.getElementById("user-box");
  const welcomeBar = document.getElementById("welcome-bar");
  const loginForm = document.getElementById("login-form");
  const registerForm = document.getElementById("register-form");
  const logoutBtn = document.getElementById("logout-btn");
  const tabs = document.querySelectorAll(".tab");

  let currentUser = null; // { name, email } أو null

  // إظهار حالة المستخدم وكتابة رسالة "نورتنا يا فلان"
  function renderUser(user) {
    currentUser = user;
    const loggedIn = Boolean(user);

    authBox.hidden = loggedIn;
    userBox.hidden = !loggedIn;
    welcomeBar.hidden = !loggedIn;

    // textContent آمن من حقن الأكواد
    document.querySelectorAll(".js-name").forEach((el) => {
      el.textContent = user ? user.name : "";
    });
    document.querySelectorAll(".js-email").forEach((el) => {
      el.textContent = user && user.email ? user.email : "";
    });
  }

  // التبديل بين تبويب تسجيل الدخول وإنشاء الحساب
  tabs.forEach((tab) => {
    tab.addEventListener("click", () => {
      const isLogin = tab.dataset.tab === "login";
      tabs.forEach((t) => t.classList.toggle("active", t === tab));
      loginForm.hidden = !isLogin;
      registerForm.hidden = isLogin;
    });
  });

  // معرفة هل المستخدم مسجّل دخول عند فتح الصفحة
  async function refreshUser() {
    try {
      const response = await fetch("/api/me");
      const data = await response.json();
      renderUser(
        data.loggedIn ? { name: data.name || data.email, email: data.email } : null
      );
    } catch {
      renderUser(null);
    }
  }

  // إنشاء حساب
  registerForm.addEventListener("submit", async (event) => {
    event.preventDefault();

    const name = registerForm.elements["name"].value.trim();
    const email = registerForm.elements["email"].value.trim();
    const password = registerForm.elements["password"].value;
    const confirm = registerForm.elements["confirm"].value;

    if (name.length < 2) {
      return showStatus(registerForm, "من فضلك أدخل اسمك.", true);
    }
    if (password.length < 8) {
      return showStatus(registerForm, "كلمة المرور يجب ألا تقل عن 8 أحرف.", true);
    }
    if (password !== confirm) {
      return showStatus(registerForm, "كلمتا المرور غير متطابقتين.", true);
    }

    const result = await postJson("/api/register", { name, email, password });
    showStatus(registerForm, result.message, !result.ok);

    if (result.ok) {
      registerForm.reset();
      // ننقل المستخدم لتبويب تسجيل الدخول
      document.querySelector(".tab[data-tab='login']").click();
      showStatus(loginForm, "تم إنشاء حسابك، سجّل دخولك الآن.", false);
    }
  });

  // تسجيل الدخول
  loginForm.addEventListener("submit", async (event) => {
    event.preventDefault();

    const email = loginForm.elements["email"].value.trim();
    const password = loginForm.elements["password"].value;

    const result = await postJson("/api/login", { email, password });

    if (result.ok) {
      loginForm.reset();
      showStatus(loginForm, "", false);
      renderUser({ name: result.data.name || result.data.email, email: result.data.email });
    } else {
      showStatus(loginForm, result.message, true);
    }
  });

  // تسجيل الخروج
  logoutBtn.addEventListener("click", async () => {
    await postJson("/api/logout");
    renderUser(null);
  });

  refreshUser();

  // ========== 4) طلب الخدمة (الضغط على بطاقة الخدمة) ==========

  const orderDialog = document.getElementById("order-dialog");
  const orderForm = document.getElementById("order-form");
  const orderServiceName = document.getElementById("order-service-name");
  const orderSubmit = document.getElementById("order-submit");
  const orderCancel = document.getElementById("order-cancel");

  let currentService = null;
  let closeTimer = null;

  document.querySelectorAll(".service-btn").forEach((button) => {
    button.addEventListener("click", () => {
      clearTimeout(closeTimer);
      currentService = button.dataset.service;
      orderServiceName.textContent = button.dataset.label;

      orderForm.reset();
      showStatus(orderForm, "", false);
      orderSubmit.disabled = false;

      // إن كان العميل مسجّل دخول نملأ اسمه تلقائياً
      if (currentUser) {
        orderForm.elements["name"].value = currentUser.name;
      }

      orderDialog.showModal();
      (currentUser ? orderForm.elements["phone"] : orderForm.elements["name"]).focus();
    });
  });

  orderCancel.addEventListener("click", () => orderDialog.close());

  // الضغط على الخلفية خارج النافذة يغلقها
  orderDialog.addEventListener("click", (event) => {
    if (event.target === orderDialog) orderDialog.close();
  });

  orderForm.addEventListener("submit", async (event) => {
    event.preventDefault();

    const name = orderForm.elements["name"].value.trim();
    const phone = normalizeDigits(orderForm.elements["phone"].value.trim());
    const notes = orderForm.elements["notes"].value.trim();

    const digitsCount = phone.replace(/\D/g, "").length;
    const phoneChars = /^\+?[0-9\s\-()]+$/;

    if (name.length < 2) {
      return showStatus(orderForm, "من فضلك أدخل اسماً صحيحاً.", true);
    }
    if (!phoneChars.test(phone) || digitsCount < 7 || digitsCount > 15) {
      return showStatus(orderForm, "من فضلك أدخل رقم هاتف صحيحاً (7 إلى 15 رقماً).", true);
    }

    orderSubmit.disabled = true; // منع الضغط المتكرر
    showStatus(orderForm, "جارٍ إرسال الطلب...", false);

    const result = await postJson("/api/orders", {
      service: currentService,
      name,
      phone,
      notes,
    });

    showStatus(orderForm, result.message, !result.ok);

    if (result.ok) {
      closeTimer = setTimeout(() => orderDialog.close(), 2500);
    } else {
      orderSubmit.disabled = false;
    }
  });

  // ========== 5) زر "العودة للأعلى" ==========

  const topButton = document.createElement("button");
  topButton.textContent = "↑";
  topButton.setAttribute("aria-label", "العودة للأعلى");
  topButton.style.cssText =
    "position:fixed;bottom:20px;left:20px;display:none;padding:10px 14px;cursor:pointer;";
  document.body.appendChild(topButton);

  window.addEventListener("scroll", () => {
    topButton.style.display = window.scrollY > 300 ? "block" : "none";
  });

  topButton.addEventListener("click", () => {
    window.scrollTo({ top: 0, behavior: "smooth" });
  });

});